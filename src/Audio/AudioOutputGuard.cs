using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace PortableMic
{
    /// <summary>
    /// 透過 Windows Core Audio COM 介面監控與保護系統預設實體喇叭輸出。
    /// 僅在明確呼叫 RestorePhysicalDefaultOutput 時才會變更系統預設播放裝置；
    /// 檢查狀態與列舉裝置完全為唯讀操作，並嚴格於單次 COM 工作階段內即時釋放所有 RCW 與 PROPVARIANT，
    /// 確保長時間常駐輪詢不產生 COM 或記憶體洩漏。
    /// </summary>
    public class AudioOutputGuard : IAudioOutputGuard
    {
        private const uint DEVICE_STATE_ACTIVE = 0x00000001;
        private const uint DEVICE_STATE_DISABLED = 0x00000002;
        private const uint STGM_READ = 0x00000000;
        private const ushort VT_EMPTY = 0;
        private const ushort VT_LPWSTR = 31;

        private static readonly PROPERTYKEY PKEY_Device_FriendlyName = new PROPERTYKEY
        {
            fmtid = new Guid(0xa45c254e, 0xdf1c, 0x4efd, 0x80, 0x20, 0x67, 0xd1, 0x46, 0xa8, 0x50, 0xe0),
            pid = 14
        };

        public AudioOutputGuard()
        {
        }

        /// <summary>
        /// 唯讀檢查目前 Windows 預設播放裝置狀態，判斷是否仍為實體喇叭（安全）或已被虛擬音訊驅動劫持。
        /// 單次呼叫僅建立與釋放一個 MMDeviceEnumerator COM 實例，避免高頻輪詢造成額外 COM 負荷。
        /// </summary>
        public GuardStatus CheckStatus(string preferredPhysicalSpeakerId)
        {
            GuardStatus status = new GuardStatus();

            string defaultId;
            string defaultName;
            List<AudioDeviceInfo> activeDevices;
            AudioDeviceInfo disabledVirtual;

            QueryRenderSnapshot(true, out defaultId, out defaultName, out activeDevices, out disabledVirtual);

            status.CurrentDefaultId = defaultId ?? string.Empty;
            status.CurrentDefaultName = defaultName ?? string.Empty;

            bool defaultIsVirtual = WaveOutBridge.IsVirtualAudioDeviceName(status.CurrentDefaultName);
            status.IsSafe = !string.IsNullOrEmpty(status.CurrentDefaultId) && !defaultIsVirtual;

            // 搜尋已安裝並啟用的虛擬麥克風驅動（優先選擇 CABLE Input / VB-Audio）
            AudioDeviceInfo preferredVirtual = null;
            List<AudioDeviceInfo> physicalDevices = new List<AudioDeviceInfo>();

            for (int i = 0; i < activeDevices.Count; i++)
            {
                AudioDeviceInfo dev = activeDevices[i];
                if (dev.IsVirtual)
                {
                    if (preferredVirtual == null)
                    {
                        preferredVirtual = dev;
                    }
                    else if (IsPreferredVirtualMicName(dev.Name) && !IsPreferredVirtualMicName(preferredVirtual.Name))
                    {
                        preferredVirtual = dev;
                    }
                }
                else
                {
                    physicalDevices.Add(dev);
                }
            }

            if (preferredVirtual != null)
            {
                status.HasVirtualMicDriver = true;
                status.VirtualTargetName = preferredVirtual.Name;
            }
            else if (disabledVirtual != null)
            {
                // 若目前沒有啟用中的虛擬裝置，回報已安裝但停用中之虛擬麥克風驅動
                status.HasVirtualMicDriver = true;
                status.VirtualTargetName = string.Format("{0}（已停用）", disabledVirtual.Name);
            }
            else
            {
                status.HasVirtualMicDriver = false;
                status.VirtualTargetName = string.Empty;
            }

            // 決定偏好的實體喇叭裝置（不修改任何系統設定）
            AudioDeviceInfo preferredPhysical = SelectPreferredPhysical(physicalDevices, preferredPhysicalSpeakerId, status.CurrentDefaultId, status.IsSafe);
            if (preferredPhysical != null)
            {
                status.PreferredPhysicalId = preferredPhysical.Id;
                status.PreferredPhysicalName = preferredPhysical.Name;
            }

            return status;
        }

        /// <summary>
        /// 唯讀列出所有目前啟用中的實體播放裝置（排除虛擬音訊驅動）。
        /// </summary>
        public List<AudioDeviceInfo> ListPhysicalPlaybackDevices()
        {
            string defaultId;
            string defaultName;
            List<AudioDeviceInfo> activeDevices;
            AudioDeviceInfo unusedDisabledVirtual;

            QueryRenderSnapshot(false, out defaultId, out defaultName, out activeDevices, out unusedDisabledVirtual);

            List<AudioDeviceInfo> physical = new List<AudioDeviceInfo>();
            for (int i = 0; i < activeDevices.Count; i++)
            {
                if (!activeDevices[i].IsVirtual)
                {
                    physical.Add(activeDevices[i]);
                }
            }

            return physical;
        }

        /// <summary>
        /// 一鍵將 Windows 預設播放裝置（一般播放、多媒體、通訊）恢復為實體喇叭。
        /// 僅於使用者明確觸發時呼叫。
        /// </summary>
        public bool RestorePhysicalDefaultOutput(string preferredPhysicalSpeakerId, out string restoredName, out string error)
        {
            restoredName = string.Empty;
            error = string.Empty;

            List<AudioDeviceInfo> physicalDevices = ListPhysicalPlaybackDevices();
            if (physicalDevices.Count == 0)
            {
                error = "找不到可用的實體喇叭或耳機輸出裝置。";
                return false;
            }

            AudioDeviceInfo target = SelectPreferredPhysical(physicalDevices, preferredPhysicalSpeakerId, string.Empty, false);
            if (target == null || string.IsNullOrEmpty(target.Id))
            {
                error = "無法決定要恢復的實體播放裝置。";
                return false;
            }

            IPolicyConfig policyConfig = null;
            try
            {
                policyConfig = (IPolicyConfig)new CPolicyConfigClient();

                int hrConsole = policyConfig.SetDefaultEndpoint(target.Id, ERole.eConsole);
                int hrMultimedia = policyConfig.SetDefaultEndpoint(target.Id, ERole.eMultimedia);
                int hrComm = policyConfig.SetDefaultEndpoint(target.Id, ERole.eCommunications);

                if (hrConsole < 0 || hrMultimedia < 0 || hrComm < 0)
                {
                    int failedHr = hrMultimedia < 0 ? hrMultimedia : (hrConsole < 0 ? hrConsole : hrComm);
                    error = string.Format("無法切換 Windows 預設播放裝置（HRESULT: 0x{0:X8}）。", failedHr);
                    return false;
                }

                restoredName = target.Name;
                return true;
            }
            catch (Exception ex)
            {
                error = string.Format("恢復實體音響輸出時發生錯誤：{0}", ex.Message);
                return false;
            }
            finally
            {
                SafeReleaseCom(policyConfig);
            }
        }

        private static bool IsPreferredVirtualMicName(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return false;
            }
            bool is16Ch = name.IndexOf("16 Ch", StringComparison.OrdinalIgnoreCase) >= 0;
            if (is16Ch)
            {
                return false;
            }
            return name.IndexOf("CABLE Input", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("VB-Audio", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static AudioDeviceInfo SelectPreferredPhysical(
            List<AudioDeviceInfo> physicalDevices,
            string preferredPhysicalSpeakerId,
            string currentDefaultId,
            bool currentDefaultIsSafe)
        {
            if (physicalDevices == null || physicalDevices.Count == 0)
            {
                return null;
            }

            // 1. 若使用者設定的偏好實體喇叭仍在作用中，優先使用
            if (!string.IsNullOrEmpty(preferredPhysicalSpeakerId))
            {
                for (int i = 0; i < physicalDevices.Count; i++)
                {
                    if (string.Equals(physicalDevices[i].Id, preferredPhysicalSpeakerId, StringComparison.OrdinalIgnoreCase))
                    {
                        return physicalDevices[i];
                    }
                }
            }

            // 2. 若目前的預設裝置本身就是實體喇叭，直接採用之
            if (currentDefaultIsSafe && !string.IsNullOrEmpty(currentDefaultId))
            {
                for (int i = 0; i < physicalDevices.Count; i++)
                {
                    if (string.Equals(physicalDevices[i].Id, currentDefaultId, StringComparison.OrdinalIgnoreCase))
                    {
                        return physicalDevices[i];
                    }
                }
            }

            // 3. 否則回傳第一個作用中的實體播放裝置
            return physicalDevices[0];
        }

        /// <summary>
        /// 在單一 MMDeviceEnumerator COM 生命週期內完成預設裝置查詢、作用中裝置列舉與必要時停用虛擬裝置掃描，
        /// 並於每個步驟結束後立即釋放對應 COM 物件，杜絕 RCW 重疊或參考計數殘留。
        /// </summary>
        private static void QueryRenderSnapshot(
            bool checkDisabledVirtualIfMissing,
            out string defaultId,
            out string defaultName,
            out List<AudioDeviceInfo> activeDevices,
            out AudioDeviceInfo disabledVirtual)
        {
            defaultId = string.Empty;
            defaultName = string.Empty;
            activeDevices = new List<AudioDeviceInfo>();
            disabledVirtual = null;

            IMMDeviceEnumerator enumerator = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();

                // 1. 查詢目前預設播放裝置並立即釋放該 IMMDevice，避免與後續列舉產生同指標 RCW 衝突
                QueryDefaultRenderEndpoint(enumerator, out defaultId, out defaultName);

                // 2. 列舉所有作用中之播放裝置
                bool hasActiveVirtual = false;
                EnumerateCollection(enumerator, DEVICE_STATE_ACTIVE, defaultId, activeDevices, out hasActiveVirtual);

                // 3. 僅當無作用中虛擬裝置且呼叫端需要時，重用同一個 enumerator 檢查停用中之虛擬裝置
                if (checkDisabledVirtualIfMissing && !hasActiveVirtual)
                {
                    List<AudioDeviceInfo> disabledDevices = new List<AudioDeviceInfo>();
                    bool unusedHasVirtual;
                    EnumerateCollection(enumerator, DEVICE_STATE_DISABLED, string.Empty, disabledDevices, out unusedHasVirtual);

                    for (int i = 0; i < disabledDevices.Count; i++)
                    {
                        AudioDeviceInfo dev = disabledDevices[i];
                        if (!dev.IsVirtual)
                        {
                            continue;
                        }
                        if (disabledVirtual == null)
                        {
                            disabledVirtual = dev;
                        }
                        else if (IsPreferredVirtualMicName(dev.Name) && !IsPreferredVirtualMicName(disabledVirtual.Name))
                        {
                            disabledVirtual = dev;
                        }
                    }
                }
            }
            catch
            {
                // 避免 COM 環境例外導致應用程式崩潰；回傳目前已收集的資訊
            }
            finally
            {
                SafeReleaseCom(enumerator);
            }
        }

        private static void QueryDefaultRenderEndpoint(IMMDeviceEnumerator enumerator, out string defaultId, out string defaultName)
        {
            defaultId = string.Empty;
            defaultName = string.Empty;

            IMMDevice defaultDevice = null;
            try
            {
                // 先試 eMultimedia，失敗時退回 eConsole
                int hrDefault = enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out defaultDevice);
                if (hrDefault < 0 || defaultDevice == null)
                {
                    SafeReleaseCom(defaultDevice);
                    defaultDevice = null;
                    hrDefault = enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, out defaultDevice);
                }

                if (hrDefault >= 0 && defaultDevice != null)
                {
                    defaultId = GetDeviceIdSafe(defaultDevice);
                    defaultName = GetDeviceFriendlyNameSafe(defaultDevice);
                }
            }
            finally
            {
                SafeReleaseCom(defaultDevice);
            }
        }

        private static void EnumerateCollection(
            IMMDeviceEnumerator enumerator,
            uint stateMask,
            string defaultId,
            List<AudioDeviceInfo> targetList,
            out bool foundVirtual)
        {
            foundVirtual = false;
            IMMDeviceCollection collection = null;
            try
            {
                int hrEnum = enumerator.EnumAudioEndpoints(EDataFlow.eRender, stateMask, out collection);
                if (hrEnum < 0 || collection == null)
                {
                    return;
                }

                uint count = 0;
                if (collection.GetCount(out count) < 0)
                {
                    return;
                }

                for (uint i = 0; i < count; i++)
                {
                    IMMDevice device = null;
                    try
                    {
                        if (collection.Item(i, out device) >= 0 && device != null)
                        {
                            string id = GetDeviceIdSafe(device);
                            string name = GetDeviceFriendlyNameSafe(device);
                            bool isVirtual = WaveOutBridge.IsVirtualAudioDeviceName(name);
                            if (isVirtual)
                            {
                                foundVirtual = true;
                            }

                            AudioDeviceInfo info = new AudioDeviceInfo();
                            info.Id = id;
                            info.WaveOutId = -1;
                            info.Name = name;
                            info.IsVirtual = isVirtual;
                            info.IsDefault = !string.IsNullOrEmpty(defaultId) &&
                                             string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase);
                            targetList.Add(info);
                        }
                    }
                    finally
                    {
                        SafeReleaseCom(device);
                    }
                }
            }
            finally
            {
                SafeReleaseCom(collection);
            }
        }

        private static string GetDeviceIdSafe(IMMDevice device)
        {
            if (device == null)
            {
                return string.Empty;
            }
            try
            {
                string id;
                if (device.GetId(out id) >= 0 && id != null)
                {
                    return id;
                }
            }
            catch
            {
            }
            return string.Empty;
        }

        private static string GetDeviceFriendlyNameSafe(IMMDevice device)
        {
            if (device == null)
            {
                return string.Empty;
            }

            IPropertyStore store = null;
            PROPVARIANT pv = new PROPVARIANT();
            try
            {
                if (device.OpenPropertyStore(STGM_READ, out store) >= 0 && store != null)
                {
                    PROPERTYKEY key = PKEY_Device_FriendlyName;
                    if (store.GetValue(ref key, out pv) >= 0)
                    {
                        if (pv.vt == VT_LPWSTR && pv.pointerValue != IntPtr.Zero)
                        {
                            string name = Marshal.PtrToStringUni(pv.pointerValue);
                            return name != null ? name.Trim() : string.Empty;
                        }
                    }
                }
            }
            catch
            {
            }
            finally
            {
                if (pv.vt != VT_EMPTY)
                {
                    try
                    {
                        PropVariantClear(ref pv);
                    }
                    catch
                    {
                    }
                }
                SafeReleaseCom(store);
            }

            return string.Empty;
        }

        private static void SafeReleaseCom(object comObj)
        {
            if (comObj != null && Marshal.IsComObject(comObj))
            {
                try
                {
                    Marshal.ReleaseComObject(comObj);
                }
                catch
                {
                }
            }
        }

        private enum EDataFlow : uint
        {
            eRender = 0,
            eCapture = 1,
            eAll = 2
        }

        private enum ERole : uint
        {
            eConsole = 0,
            eMultimedia = 1,
            eCommunications = 2
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPERTYKEY
        {
            public Guid fmtid;
            public uint pid;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct PROPVARIANT
        {
            [FieldOffset(0)]
            public ushort vt;
            [FieldOffset(2)]
            public ushort wReserved1;
            [FieldOffset(4)]
            public ushort wReserved2;
            [FieldOffset(6)]
            public ushort wReserved3;
            [FieldOffset(8)]
            public IntPtr pointerValue;
            [FieldOffset(16)]
            public IntPtr extraValue;
        }

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PROPVARIANT pvar);

        [ComImport]
        [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumerator
        {
        }

        [ComImport]
        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig]
            int EnumAudioEndpoints(EDataFlow dataFlow, uint dwStateMask, out IMMDeviceCollection ppDevices);

            [PreserveSig]
            int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice ppEndpoint);

            [PreserveSig]
            int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);

            [PreserveSig]
            int RegisterEndpointNotificationCallback(IntPtr pClient);

            [PreserveSig]
            int UnregisterEndpointNotificationCallback(IntPtr pClient);
        }

        [ComImport]
        [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            [PreserveSig]
            int GetCount(out uint pcDevices);

            [PreserveSig]
            int Item(uint nDevice, out IMMDevice ppDevice);
        }

        [ComImport]
        [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig]
            int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);

            [PreserveSig]
            int OpenPropertyStore(uint stgmAccess, out IPropertyStore ppProperties);

            [PreserveSig]
            int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);

            [PreserveSig]
            int GetState(out uint pdwState);
        }

        [ComImport]
        [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig]
            int GetCount(out uint cProps);

            [PreserveSig]
            int GetAt(uint iProp, out PROPERTYKEY pkey);

            [PreserveSig]
            int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);

            [PreserveSig]
            int SetValue(ref PROPERTYKEY key, ref PROPVARIANT propvar);

            [PreserveSig]
            int Commit();
        }

        [ComImport]
        [Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
        private class CPolicyConfigClient
        {
        }

        [ComImport]
        [Guid("F8679F50-850A-41CF-9C72-430F290290C8")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPolicyConfig
        {
            [PreserveSig]
            int GetMixFormat();

            [PreserveSig]
            int GetDeviceFormat();

            [PreserveSig]
            int ResetDeviceFormat([In, MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName);

            [PreserveSig]
            int SetDeviceFormat();

            [PreserveSig]
            int GetProcessingPeriod();

            [PreserveSig]
            int SetProcessingPeriod();

            [PreserveSig]
            int GetShareMode();

            [PreserveSig]
            int SetShareMode();

            [PreserveSig]
            int GetPropertyValue();

            [PreserveSig]
            int SetPropertyValue();

            [PreserveSig]
            int SetDefaultEndpoint([In, MarshalAs(UnmanagedType.LPWStr)] string wszDeviceId, [In] ERole eRole);

            [PreserveSig]
            int SetEndpointVisibility();
        }
    }
}
