using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace UUAutoBoost
{
    public class AppConfig
    {
        private static readonly object SaveLock = new object();
        private volatile bool _autoStartUu;
        private volatile bool _autoStopOnExit;
        private volatile bool _monitoringEnabled;

        public string UuCliPath { get; set; }
        public int PollIntervalSeconds { get; set; }
        public bool AutoStartUu
        {
            get { return _autoStartUu; }
            set { _autoStartUu = value; }
        }
        public bool AutoStopOnExit
        {
            get { return _autoStopOnExit; }
            set { _autoStopOnExit = value; }
        }
        public int ExitDelaySeconds { get; set; }
        public bool StartMinimized { get; set; }
        public bool MinimizeToTrayOnClose { get; set; }
        public bool MonitoringEnabled
        {
            get { return _monitoringEnabled; }
            set { _monitoringEnabled = value; }
        }
        public List<GameRule> Games { get; set; }

        public AppConfig()
        {
            UuCliPath = "";
            PollIntervalSeconds = 3;
            AutoStartUu = true;
            AutoStopOnExit = true;
            ExitDelaySeconds = 15;
            StartMinimized = false;
            MinimizeToTrayOnClose = true;
            MonitoringEnabled = true;
            Games = new List<GameRule>();
        }

        public static string GetConfigPath()
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            return Path.Combine(exeDir, "config.json");
        }

        public static AppConfig Load()
        {
            string path = GetConfigPath();
            if (!File.Exists(path))
            {
                return new AppConfig();
            }

            try
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                AppConfig cfg = serializer.Deserialize<AppConfig>(json);
                if (cfg == null)
                {
                    return new AppConfig();
                }
                if (cfg.Games == null)
                {
                    cfg.Games = new List<GameRule>();
                }
                if (cfg.PollIntervalSeconds < 1)
                {
                    cfg.PollIntervalSeconds = 3;
                }
                if (cfg.ExitDelaySeconds < 0)
                {
                    cfg.ExitDelaySeconds = 15;
                }
                return cfg;
            }
            catch
            {
                return new AppConfig();
            }
        }

        public void Save()
        {
            lock (SaveLock)
            {
                string error;
                TryWriteConfig(this, out error);
            }
        }

        public bool TrySaveTimingSettings(int pollIntervalSeconds, int exitDelaySeconds, out string error)
        {
            lock (SaveLock)
            {
                AppConfig updated = (AppConfig)MemberwiseClone();
                updated.PollIntervalSeconds = pollIntervalSeconds;
                updated.ExitDelaySeconds = exitDelaySeconds;
                if (!TryWriteConfig(updated, out error))
                {
                    return false;
                }

                PollIntervalSeconds = pollIntervalSeconds;
                ExitDelaySeconds = exitDelaySeconds;
                return true;
            }
        }

        private static bool TryWriteConfig(AppConfig config, out string error)
        {
            error = "";
            string path = GetConfigPath();
            string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                string formatted;
                lock (config.Games)
                {
                    JavaScriptSerializer serializer = new JavaScriptSerializer();
                    formatted = JsonFormatter.PrettyPrint(serializer.Serialize(config));
                }

                UTF8Encoding utf8NoBom = new UTF8Encoding(false);
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    try
                    {
                        File.WriteAllText(tempPath, formatted, utf8NoBom);
                        if (File.Exists(path))
                        {
                            File.Replace(tempPath, path, null);
                        }
                        else
                        {
                            File.Move(tempPath, path);
                        }
                        error = "";
                        return true;
                    }
                    catch (IOException ex)
                    {
                        error = ex.Message;
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        error = ex.Message;
                    }
                    if (attempt < 2) Thread.Sleep(100 * (attempt + 1));
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            finally
            {
                try { File.Delete(tempPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            return false;
        }
    }

    public class GameRule
    {
        public string Id { get; set; }
        public string DisplayName { get; set; }
        public string UuGameId { get; set; }
        public string UuGameName { get; set; }
        public string ZoneId { get; set; }
        public string ZoneName { get; set; }
        public string ServerId { get; set; }
        public string ServerName { get; set; }
        private string _processNames;
        private List<string> _normalizedNames;

        public string ProcessNames
        {
            get { return _processNames; }
            set
            {
                _processNames = value;
                _normalizedNames = NormalizeNames(value);
            }
        }
        public bool Enabled { get; set; }

        public GameRule()
        {
            Id = Guid.NewGuid().ToString("N");
            DisplayName = "";
            UuGameId = "";
            UuGameName = "";
            ZoneId = "";
            ZoneName = "";
            ServerId = "";
            ServerName = "";
            ProcessNames = "";
            Enabled = true;
        }

        internal GameRule Copy()
        {
            return (GameRule)MemberwiseClone();
        }

        public List<string> GetNormalizedProcessList()
        {
            return new List<string>(_normalizedNames);
        }

        internal string FindRunningProcess(HashSet<string> processes)
        {
            if (processes == null || _normalizedNames == null)
            {
                return "";
            }
            foreach (string name in _normalizedNames)
            {
                if (processes.Contains(name)) return name;
            }
            return "";
        }

        private static List<string> NormalizeNames(string processNames)
        {
            List<string> result = new List<string>();
            if (string.IsNullOrWhiteSpace(processNames))
            {
                return result;
            }

            string[] parts = processNames.Split(new char[] { ',', ';', '\n', '\r', '，', '；' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string item = parts[i].Trim();
                if (item.Length == 0)
                {
                    continue;
                }
                if (item.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    item = item.Substring(0, item.Length - 4);
                }
                if (item.Length > 0 && !result.Contains(item.ToLowerInvariant()))
                {
                    result.Add(item.ToLowerInvariant());
                }
            }
            return result;
        }

        public string GetRegionSummary()
        {
            if (!string.IsNullOrWhiteSpace(ZoneName) && !string.IsNullOrWhiteSpace(ServerName))
            {
                return string.Format("{0} / {1}", ZoneName, ServerName);
            }
            if (!string.IsNullOrWhiteSpace(ZoneId) && !string.IsNullOrWhiteSpace(ServerId))
            {
                return string.Format("区 {0} / 服 {1}", ZoneId, ServerId);
            }
            return "默认区服";
        }
    }

    public enum GameBoostPhase
    {
        Idle,
        StartingUu,
        StartingBoost,
        Boosting,
        ExitPending,
        Cooldown
    }

    public class GameRuntimeState
    {
        public string RuleId { get; set; }
        public GameBoostPhase Phase { get; set; }
        public bool ProcessRunning { get; set; }
        public string MatchedProcess { get; set; }
        public bool ManagedByApp { get; set; }
        public DateTime? ExitDetectedAt { get; set; }
        public DateTime? CooldownUntil { get; set; }
        public string NodeName { get; set; }
        public string RegionName { get; set; }
        public int Ping { get; set; }
        public double PacketLoss { get; set; }
        public string StatusMessage { get; set; }

        public GameRuntimeState()
        {
            RuleId = "";
            Phase = GameBoostPhase.Idle;
            ProcessRunning = false;
            MatchedProcess = "";
            ManagedByApp = false;
            NodeName = "";
            RegionName = "";
            Ping = -1;
            PacketLoss = -1;
            StatusMessage = "等待游戏启动";
        }
    }

    public class UuDoctorInfo
    {
        public bool Installed { get; set; }
        public bool Running { get; set; }
        public bool Updating { get; set; }
        public bool ServiceAvailable { get; set; }
        public int ServicePort { get; set; }
        public string InstallPath { get; set; }
        public string Status { get; set; }

        public UuDoctorInfo()
        {
            InstallPath = "";
            Status = "unknown";
        }
    }

    public class UuGameItem
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public List<UuZoneItem> Zones { get; set; }

        public UuGameItem()
        {
            Id = "";
            Name = "";
            Zones = new List<UuZoneItem>();
        }

        public override string ToString()
        {
            return string.Format("{0} (ID: {1})", Name, Id);
        }
    }

    public class UuZoneItem
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public List<UuServerItem> Servers { get; set; }

        public UuZoneItem()
        {
            Id = "";
            Name = "";
            Servers = new List<UuServerItem>();
        }

        public override string ToString()
        {
            return Name;
        }
    }

    public class UuServerItem
    {
        public string Id { get; set; }
        public string Name { get; set; }

        public UuServerItem()
        {
            Id = "";
            Name = "";
        }

        public override string ToString()
        {
            return Name;
        }
    }

    public class UuBoosterStatus
    {
        public string GameId { get; set; }
        public string GameName { get; set; }
        public string RegionId { get; set; }
        public string RegionName { get; set; }
        public string NodeId { get; set; }
        public string NodeName { get; set; }
        public string NodeMode { get; set; }
        public string Status { get; set; }
        public int Ping { get; set; }
        public double PacketLoss { get; set; }

        public UuBoosterStatus()
        {
            GameId = "";
            GameName = "";
            RegionId = "";
            RegionName = "";
            NodeId = "";
            NodeName = "";
            NodeMode = "";
            Status = "not_boosting";
            Ping = -1;
            PacketLoss = -1;
        }
    }

    public class UuStatusSummary
    {
        public bool IsBoosting { get; set; }
        public int Count { get; set; }
        public List<UuBoosterStatus> Boosters { get; set; }

        public UuStatusSummary()
        {
            Boosters = new List<UuBoosterStatus>();
        }
    }

    public class UuCommandResult<T>
    {
        public bool Success { get; set; }
        public T Data { get; set; }
        public string ErrorCode { get; set; }
        public string ErrorMessage { get; set; }

        public UuCommandResult()
        {
            ErrorCode = "";
            ErrorMessage = "";
        }
    }

    public static class JsonFormatter
    {
        public static string PrettyPrint(string json)
        {
            if (string.IsNullOrEmpty(json))
            {
                return "{}";
            }

            StringBuilder sb = new StringBuilder();
            bool inQuotes = false;
            bool escaped = false;
            int indent = 0;

            for (int i = 0; i < json.Length; i++)
            {
                char ch = json[i];
                if (inQuotes)
                {
                    sb.Append(ch);
                    if (escaped)
                    {
                        escaped = false;
                    }
                    else if (ch == '\\')
                    {
                        escaped = true;
                    }
                    else if (ch == '"')
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    switch (ch)
                    {
                        case '"':
                            inQuotes = true;
                            sb.Append(ch);
                            break;
                        case '{':
                        case '[':
                            sb.Append(ch);
                            indent++;
                            sb.AppendLine();
                            AppendIndent(sb, indent);
                            break;
                        case '}':
                        case ']':
                            indent = Math.Max(0, indent - 1);
                            sb.AppendLine();
                            AppendIndent(sb, indent);
                            sb.Append(ch);
                            break;
                        case ',':
                            sb.Append(ch);
                            sb.AppendLine();
                            AppendIndent(sb, indent);
                            break;
                        case ':':
                            sb.Append(": ");
                            break;
                        default:
                            if (!char.IsWhiteSpace(ch))
                            {
                                sb.Append(ch);
                            }
                            break;
                    }
                }
            }
            return sb.ToString();
        }

        private static void AppendIndent(StringBuilder sb, int level)
        {
            for (int i = 0; i < level * 2; i++)
            {
                sb.Append(' ');
            }
        }
    }
}
