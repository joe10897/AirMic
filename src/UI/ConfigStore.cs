using System;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace PortableMic
{
    public class ConfigStore
    {
        private readonly string _configPath;

        public ConfigStore()
            : this(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json"))
        {
        }

        public ConfigStore(string configPath)
        {
            if (string.IsNullOrWhiteSpace(configPath))
            {
                _configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json");
            }
            else
            {
                _configPath = configPath;
            }
        }

        public string ConfigPath
        {
            get { return _configPath; }
        }

        public AppConfig Load()
        {
            AppConfig defaults = CreateDefault();
            try
            {
                if (!File.Exists(_configPath))
                {
                    return defaults;
                }

                string json = File.ReadAllText(_configPath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return defaults;
                }

                JavaScriptSerializer serializer = new JavaScriptSerializer();
                AppConfig loaded = serializer.Deserialize<AppConfig>(json);
                if (loaded == null)
                {
                    return defaults;
                }

                Sanitize(loaded);
                return loaded;
            }
            catch
            {
                return defaults;
            }
        }

        public void Save(AppConfig config)
        {
            if (config == null)
            {
                return;
            }

            Sanitize(config);

            try
            {
                string dir = Path.GetDirectoryName(_configPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string json = FormatPrettyJson(config);
                string tempPath = _configPath + ".tmp";
                File.WriteAllText(tempPath, json, new UTF8Encoding(false));
                if (File.Exists(_configPath))
                {
                    File.Delete(_configPath);
                }
                File.Move(tempPath, _configPath);
            }
            catch
            {
                // Ignore disk write errors so UI never crashes on read-only paths.
            }
        }

        public static AppConfig CreateDefault()
        {
            AppConfig cfg = new AppConfig();
            cfg.Language = Localization.LangZhTw;
            cfg.Port = 8443;
            cfg.Gain = 1.0f;
            cfg.TargetVirtualDeviceName = string.Empty;
            cfg.PreferredPhysicalSpeakerId = string.Empty;
            cfg.MinimizeToTray = true;
            cfg.AutoTriggerMode = (int)AutoTriggerMode.VoiceTypingOnly;
            return cfg;
        }

        private static void Sanitize(AppConfig config)
        {
            // Force Traditional Chinese if unset or blank regardless of OS locale.
            config.Language = Localization.NormalizeLanguage(config.Language);

            if (config.Port < 1024 || config.Port > 65535)
            {
                config.Port = 8443;
            }
            if (float.IsNaN(config.Gain) || float.IsInfinity(config.Gain))
            {
                config.Gain = 1.0f;
            }
            if (config.Gain < 0.5f)
            {
                config.Gain = 0.5f;
            }
            else if (config.Gain > 2.0f)
            {
                config.Gain = 2.0f;
            }
            if (config.TargetVirtualDeviceName == null)
            {
                config.TargetVirtualDeviceName = string.Empty;
            }
            if (config.PreferredPhysicalSpeakerId == null)
            {
                config.PreferredPhysicalSpeakerId = string.Empty;
            }
            if (config.AutoTriggerMode < (int)AutoTriggerMode.Off ||
                config.AutoTriggerMode > (int)AutoTriggerMode.AnyCaptureApp)
            {
                config.AutoTriggerMode = (int)AutoTriggerMode.VoiceTypingOnly;
            }
        }

        private static string FormatPrettyJson(AppConfig c)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendFormat("  \"Language\": \"{0}\",\r\n", EscapeJson(c.Language));
            sb.AppendFormat("  \"Port\": {0},\r\n", c.Port);
            sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, "  \"Gain\": {0:0.00},\r\n", c.Gain);
            sb.AppendFormat("  \"TargetVirtualDeviceName\": \"{0}\",\r\n", EscapeJson(c.TargetVirtualDeviceName));
            sb.AppendFormat("  \"PreferredPhysicalSpeakerId\": \"{0}\",\r\n", EscapeJson(c.PreferredPhysicalSpeakerId));
            sb.AppendFormat("  \"MinimizeToTray\": {0},\r\n", c.MinimizeToTray ? "true" : "false");
            sb.AppendFormat("  \"AutoTriggerMode\": {0}\r\n", c.AutoTriggerMode);
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static string EscapeJson(string s)
        {
            if (string.IsNullOrEmpty(s))
            {
                return string.Empty;
            }
            StringBuilder sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                switch (ch)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < 0x20)
                        {
                            sb.AppendFormat("\\u{0:x4}", (int)ch);
                        }
                        else
                        {
                            sb.Append(ch);
                        }
                        break;
                }
            }
            return sb.ToString();
        }
    }
}
