using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace UUAutoBoost
{
    public class UuCliClient
    {
        internal const string OperationCancelled = "OPERATION_CANCELLED";

        private readonly SemaphoreSlim _cliLock = new SemaphoreSlim(1, 1);
        private string _configuredPath = "";
        private string _cachedResolvedPath = "";
        private DateTime _uuSeenWithoutPortSinceUtc = DateTime.MinValue;

        public void SetConfiguredPath(string path)
        {
            _configuredPath = path == null ? "" : path.Trim();
            _cachedResolvedPath = "";
        }

        public string ResolveCliPath()
        {
            if (!string.IsNullOrWhiteSpace(_configuredPath))
            {
                return File.Exists(_configuredPath) ? _configuredPath : "";
            }

            string cached = _cachedResolvedPath;
            if (!string.IsNullOrEmpty(cached) && File.Exists(cached))
            {
                return cached;
            }

            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string[] candidates = new string[]
            {
                Path.Combine(baseDir, "uu-cli.exe"),
                Path.Combine(baseDir, "bin", "uu-cli.exe"),
                Path.Combine(appData, "Netease", "UU", "netease-uu-booster", "bin", "uu-cli.exe"),
                Path.Combine(userProfile, ".gemini", "skills", "netease-uu-booster", "bin", "uu-cli.exe"),
                Path.Combine(userProfile, ".codex", "skills", "netease-uu-booster", "bin", "uu-cli.exe"),
                Path.Combine(userProfile, ".claude", "skills", "netease-uu-booster", "bin", "uu-cli.exe"),
                Path.Combine(userProfile, ".gemini", "config", "skills", "netease-uu-booster", "bin", "uu-cli.exe"),
                @"C:\Program Files (x86)\Netease\UU\uu-cli.exe",
                @"C:\Program Files (x86)\Netease\UU\bin\uu-cli.exe",
                @"C:\Program Files\Netease\UU\uu-cli.exe",
                @"C:\Program Files\Netease\UU\bin\uu-cli.exe"
            };

            for (int i = 0; i < candidates.Length; i++)
            {
                if (File.Exists(candidates[i]))
                {
                    _cachedResolvedPath = candidates[i];
                    return candidates[i];
                }
            }

            return "";
        }

        public async Task<UuCommandResult<UuDoctorInfo>> DoctorAsync()
        {
            if (!string.IsNullOrEmpty(ResolveCliPath()))
            {
                HashSet<string> runningProcs = ProcessScanner.GetRunningProcessNames();
                string localInstallDir = UuEnvironment.DetectInstallDirectory();
                if (!string.IsNullOrEmpty(localInstallDir))
                {
                    if (!UuEnvironment.IsUuRunningFast(runningProcs))
                    {
                        _uuSeenWithoutPortSinceUtc = DateTime.MinValue;
                        UuCommandResult<UuDoctorInfo> fastStopped = new UuCommandResult<UuDoctorInfo>();
                        fastStopped.Success = true;
                        fastStopped.Data = new UuDoctorInfo
                        {
                            Installed = true,
                            Running = false,
                            Updating = false,
                            ServiceAvailable = false,
                            ServicePort = 0,
                            InstallPath = localInstallDir,
                            Status = "not_running"
                        };
                        return fastStopped;
                    }

                    if (!UuEnvironment.IsMainUuProcessRunning(runningProcs))
                    {
                        UuCommandResult<UuDoctorInfo> fastStarting = new UuCommandResult<UuDoctorInfo>();
                        fastStarting.Success = true;
                        fastStarting.Data = new UuDoctorInfo
                        {
                            Installed = true,
                            Running = true,
                            Updating = runningProcs.Contains("update"),
                            ServiceAvailable = false,
                            ServicePort = 0,
                            InstallPath = localInstallDir,
                            Status = "service_unavailable"
                        };
                        return fastStarting;
                    }

                    bool? hasPort = UuEnvironment.HasUuClientListeningPort();
                    if (hasPort.HasValue)
                    {
                        if (hasPort.Value)
                        {
                            _uuSeenWithoutPortSinceUtc = DateTime.MinValue;
                        }
                        else
                        {
                            DateTime nowUtc = DateTime.UtcNow;
                            if (_uuSeenWithoutPortSinceUtc == DateTime.MinValue)
                            {
                                _uuSeenWithoutPortSinceUtc = nowUtc;
                            }
                            if ((nowUtc - _uuSeenWithoutPortSinceUtc).TotalSeconds < 12.0)
                            {
                                UuCommandResult<UuDoctorInfo> waitingPort = new UuCommandResult<UuDoctorInfo>();
                                waitingPort.Success = true;
                                waitingPort.Data = new UuDoctorInfo
                                {
                                    Installed = true,
                                    Running = true,
                                    Updating = runningProcs.Contains("update"),
                                    ServiceAvailable = false,
                                    ServicePort = 0,
                                    InstallPath = localInstallDir,
                                    Status = "service_unavailable"
                                };
                                return waitingPort;
                            }
                        }
                    }
                }
            }

            UuCommandResult<Dictionary<string, object>> raw = await RunJsonAsync("--json doctor", 45000);
            UuCommandResult<UuDoctorInfo> result = new UuCommandResult<UuDoctorInfo>();
            result.Success = raw.Success;
            result.ErrorCode = raw.ErrorCode;
            result.ErrorMessage = raw.ErrorMessage;

            if (raw.Success && raw.Data != null)
            {
                UuDoctorInfo info = new UuDoctorInfo();
                info.Installed = GetBool(raw.Data, "installed");
                info.Running = GetBool(raw.Data, "running");
                info.Updating = GetBool(raw.Data, "updating");
                info.ServiceAvailable = GetBool(raw.Data, "serviceAvailable");
                info.ServicePort = GetInt(raw.Data, "servicePort");
                info.InstallPath = GetString(raw.Data, "installPath");
                info.Status = GetString(raw.Data, "status");
                result.Data = info;
            }
            return result;
        }

        public Task<UuCommandResult<string>> StartUuClientAsync()
        {
            return StartUuClientAsync(null);
        }

        internal async Task<UuCommandResult<string>> StartUuClientAsync(Func<bool> canRun)
        {
            UuCommandResult<string> result = new UuCommandResult<string>();
            if (canRun != null && !canRun())
            {
                result.ErrorCode = OperationCancelled;
                return result;
            }

            if (UuEnvironment.IsUuRunningFast())
            {
                result.Success = true;
                result.Data = "UU Booster is already running";
                return result;
            }

            // Launch uu_launcher.exe directly instead of `uu-cli.exe --json start`.
            // `uu-cli.exe --json start` scans closed ports for ~20s before launching and ~20s+ after launching,
            // which routinely exceeds 30-40s on cold boot.
            string launcherPath = UuEnvironment.FindLauncherExecutable(null);
            if (!string.IsNullOrEmpty(launcherPath))
            {
                UuCommandResult<string> directResult = await Task.Run(delegate
                {
                    UuCommandResult<string> r = new UuCommandResult<string>();
                    if (canRun != null && !canRun())
                    {
                        r.ErrorCode = OperationCancelled;
                        return r;
                    }
                    try
                    {
                        ProcessStartInfo psi = new ProcessStartInfo();
                        psi.FileName = launcherPath;
                        psi.WorkingDirectory = Path.GetDirectoryName(launcherPath);
                        psi.UseShellExecute = true;
                        Process started = Process.Start(psi);
                        if (started != null)
                        {
                            started.Dispose();
                        }
                        r.Success = true;
                        r.Data = "UU Booster started";
                        return r;
                    }
                    catch (System.ComponentModel.Win32Exception ex)
                    {
                        if (ex.NativeErrorCode == 1223)
                        {
                            r.Success = false;
                            r.ErrorCode = "UAC_CANCELLED";
                            r.ErrorMessage = "已取消 UAC 授权，未能启动 UU 加速器";
                            return r;
                        }
                        r.Success = false;
                        r.ErrorCode = "DIRECT_START_FAILED";
                        r.ErrorMessage = ex.Message;
                        return r;
                    }
                    catch (Exception ex)
                    {
                        r.Success = false;
                        r.ErrorCode = "DIRECT_START_FAILED";
                        r.ErrorMessage = ex.Message;
                        return r;
                    }
                });

                if (directResult.Success
                    || directResult.ErrorCode == OperationCancelled
                    || directResult.ErrorCode == "UAC_CANCELLED")
                {
                    return directResult;
                }
            }

            UuCommandResult<Dictionary<string, object>> raw = await RunJsonAsync("--json start", 90000, canRun);
            result.Success = raw.Success;
            result.ErrorCode = raw.ErrorCode;
            result.ErrorMessage = raw.ErrorMessage;
            if (raw.Success && raw.Data != null)
            {
                result.Data = GetString(raw.Data, "message");
            }
            return result;
        }

        public async Task<UuCommandResult<List<UuGameItem>>> SearchGamesAsync(string keyword)
        {
            UuCommandResult<List<UuGameItem>> fastFail;
            if (TryFastFailWhenUuNotRunning(out fastFail))
            {
                fastFail.Data = new List<UuGameItem>();
                return fastFail;
            }

            string safe = EscapeArg(keyword);
            UuCommandResult<Dictionary<string, object>> raw = await RunJsonAsync(string.Format("--json games --search \"{0}\"", safe), 30000);
            return ParseGamesResult(raw);
        }

        public async Task<UuCommandResult<UuGameItem>> GetGameDetailsAsync(string gameId)
        {
            UuCommandResult<UuGameItem> fastFail;
            if (TryFastFailWhenUuNotRunning(out fastFail))
            {
                return fastFail;
            }

            string safe = EscapeArg(gameId);
            UuCommandResult<Dictionary<string, object>> raw = await RunJsonAsync(string.Format("--json games --id \"{0}\"", safe), 30000);
            UuCommandResult<List<UuGameItem>> listRes = ParseGamesResult(raw);
            UuCommandResult<UuGameItem> result = new UuCommandResult<UuGameItem>();
            result.Success = listRes.Success;
            result.ErrorCode = listRes.ErrorCode;
            result.ErrorMessage = listRes.ErrorMessage;
            if (listRes.Success && listRes.Data != null && listRes.Data.Count > 0)
            {
                result.Data = listRes.Data[0];
            }
            return result;
        }

        public Task<UuCommandResult<string>> StartBoostAsync(string gameId, string zoneId, string serverId)
        {
            return StartBoostAsync(gameId, zoneId, serverId, null);
        }

        internal async Task<UuCommandResult<string>> StartBoostAsync(string gameId, string zoneId, string serverId, Func<bool> canRun)
        {
            UuCommandResult<string> fastFail;
            if (TryFastFailWhenUuNotRunning(out fastFail))
            {
                return fastFail;
            }

            StringBuilder args = new StringBuilder();
            args.AppendFormat("--json start --id \"{0}\"", EscapeArg(gameId));
            if (!string.IsNullOrWhiteSpace(zoneId) && !string.IsNullOrWhiteSpace(serverId))
            {
                args.AppendFormat(" --zone \"{0}\" --server \"{1}\"", EscapeArg(zoneId), EscapeArg(serverId));
            }

            UuCommandResult<Dictionary<string, object>> raw = await RunJsonAsync(args.ToString(), 60000, canRun);
            UuCommandResult<string> result = new UuCommandResult<string>();
            result.Success = raw.Success;
            result.ErrorCode = raw.ErrorCode;
            result.ErrorMessage = raw.ErrorMessage;
            if (raw.Success && raw.Data != null)
            {
                result.Data = GetString(raw.Data, "message");
            }
            return result;
        }

        public Task<UuCommandResult<string>> StopBoostAsync(string gameId)
        {
            return StopBoostAsync(gameId, null);
        }

        internal async Task<UuCommandResult<string>> StopBoostAsync(string gameId, Func<bool> canRun)
        {
            UuCommandResult<string> fastFail;
            if (TryFastFailWhenUuNotRunning(out fastFail))
            {
                return fastFail;
            }

            string args = string.IsNullOrWhiteSpace(gameId)
                ? "--json stop --all"
                : string.Format("--json stop --id \"{0}\"", EscapeArg(gameId));

            UuCommandResult<Dictionary<string, object>> raw = await RunJsonAsync(args, 30000, canRun);
            UuCommandResult<string> result = new UuCommandResult<string>();
            result.Success = raw.Success;
            result.ErrorCode = raw.ErrorCode;
            result.ErrorMessage = raw.ErrorMessage;
            if (raw.Success && raw.Data != null)
            {
                result.Data = GetString(raw.Data, "message");
            }
            return result;
        }

        public async Task<UuCommandResult<UuStatusSummary>> GetStatusAsync()
        {
            UuCommandResult<UuStatusSummary> fastFail;
            if (TryFastFailWhenUuNotRunning(out fastFail))
            {
                return fastFail;
            }

            UuCommandResult<Dictionary<string, object>> raw = await RunJsonAsync("--json status", 30000);
            UuCommandResult<UuStatusSummary> result = new UuCommandResult<UuStatusSummary>();
            result.Success = raw.Success;
            result.ErrorCode = raw.ErrorCode;
            result.ErrorMessage = raw.ErrorMessage;

            if (raw.Success && raw.Data != null)
            {
                UuStatusSummary summary = new UuStatusSummary();
                summary.IsBoosting = GetFirstBool(raw.Data, "isBoosting", "is_boosting");
                summary.Count = GetFirstInt(raw.Data, 0, "count");

                ArrayList boosters = GetArray(raw.Data, "boosters");
                if (boosters != null)
                {
                    for (int i = 0; i < boosters.Count; i++)
                    {
                        Dictionary<string, object> b = boosters[i] as Dictionary<string, object>;
                        if (b == null)
                        {
                            continue;
                        }
                        UuBoosterStatus item = new UuBoosterStatus();
                        item.GameId = GetFirstString(b, "gameId", "game_id", "id");
                        item.GameName = GetFirstString(b, "gameName", "game_name", "name");
                        item.RegionId = GetFirstString(b, "regionId", "region_id", "zoneId", "zone_id");
                        item.RegionName = GetFirstString(b, "regionName", "region_name", "zoneName", "zone_name");
                        item.NodeId = GetFirstString(b, "nodeId", "node_id");
                        item.NodeName = GetFirstString(b, "nodeName", "node_name");
                        item.NodeMode = GetFirstString(b, "nodeMode", "node_mode");
                        item.Status = GetFirstString(b, "status");
                        item.Ping = GetFirstInt(b, -1, "ping", "delay", "latency");
                        item.PacketLoss = GetFirstDouble(b, -1, "packetLoss", "packet_loss", "loss");
                        summary.Boosters.Add(item);
                    }
                }
                result.Data = summary;
            }
            return result;
        }

        private UuCommandResult<List<UuGameItem>> ParseGamesResult(UuCommandResult<Dictionary<string, object>> raw)
        {
            UuCommandResult<List<UuGameItem>> result = new UuCommandResult<List<UuGameItem>>();
            result.Success = raw.Success;
            result.ErrorCode = raw.ErrorCode;
            result.ErrorMessage = raw.ErrorMessage;
            result.Data = new List<UuGameItem>();

            if (raw.Success && raw.Data != null)
            {
                ArrayList games = GetArray(raw.Data, "games");
                if (games != null)
                {
                    for (int i = 0; i < games.Count; i++)
                    {
                        Dictionary<string, object> g = games[i] as Dictionary<string, object>;
                        if (g == null)
                        {
                            continue;
                        }
                        UuGameItem item = new UuGameItem();
                        item.Id = GetFirstString(g, "game_id", "gameId", "id");
                        item.Name = GetFirstString(g, "game_name", "gameName", "name");

                        ArrayList zones = GetArray(g, "zones");
                        if (zones != null)
                        {
                            for (int z = 0; z < zones.Count; z++)
                            {
                                Dictionary<string, object> zd = zones[z] as Dictionary<string, object>;
                                if (zd == null)
                                {
                                    continue;
                                }
                                UuZoneItem zone = new UuZoneItem();
                                zone.Id = GetFirstString(zd, "zone_id", "zoneId", "id");
                                zone.Name = GetFirstString(zd, "zone_name", "zoneName", "name");

                                ArrayList servers = GetArray(zd, "servers");
                                if (servers != null)
                                {
                                    for (int s = 0; s < servers.Count; s++)
                                    {
                                        Dictionary<string, object> sd = servers[s] as Dictionary<string, object>;
                                        if (sd == null)
                                        {
                                            continue;
                                        }
                                        UuServerItem srv = new UuServerItem();
                                        srv.Id = GetFirstString(sd, "server_id", "serverId", "id");
                                        srv.Name = GetFirstString(sd, "server_name", "serverName", "name");
                                        zone.Servers.Add(srv);
                                    }
                                }
                                item.Zones.Add(zone);
                            }
                        }
                        result.Data.Add(item);
                    }
                }
            }

            return result;
        }

        private async Task<UuCommandResult<Dictionary<string, object>>> RunJsonAsync(string arguments, int timeoutMs, Func<bool> canRun = null)
        {
            UuCommandResult<Dictionary<string, object>> result = new UuCommandResult<Dictionary<string, object>>();
            string cliPath = ResolveCliPath();
            if (string.IsNullOrEmpty(cliPath))
            {
                result.Success = false;
                result.ErrorCode = "CLI_NOT_FOUND";
                result.ErrorMessage = "未找到 uu-cli.exe，请在设置中指定路径或开启 UU 加速器的 AI 连接授权。";
                return result;
            }

            await _cliLock.WaitAsync();
            try
            {
                return await Task.Run(delegate
                {
                    return ExecuteProcessSync(cliPath, arguments, timeoutMs, canRun);
                });
            }
            finally
            {
                _cliLock.Release();
            }
        }

        private UuCommandResult<Dictionary<string, object>> ExecuteProcessSync(string cliPath, string arguments, int timeoutMs, Func<bool> canRun)
        {
            UuCommandResult<Dictionary<string, object>> result = new UuCommandResult<Dictionary<string, object>>();
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = cliPath;
                psi.Arguments = arguments;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                psi.StandardErrorEncoding = Encoding.UTF8;
                psi.WorkingDirectory = Path.GetDirectoryName(cliPath);

                using (Process proc = new Process())
                {
                    proc.StartInfo = psi;
                    object syncGate = new object();
                    StringBuilder stdout = new StringBuilder();
                    StringBuilder stderr = new StringBuilder();
                    bool stdoutEof = false;
                    bool stderrEof = false;

                    proc.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e)
                    {
                        lock (syncGate)
                        {
                            if (e.Data != null)
                            {
                                stdout.AppendLine(e.Data);
                            }
                            else
                            {
                                stdoutEof = true;
                                Monitor.PulseAll(syncGate);
                            }
                        }
                    };
                    proc.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                    {
                        lock (syncGate)
                        {
                            if (e.Data != null)
                            {
                                stderr.AppendLine(e.Data);
                            }
                            else
                            {
                                stderrEof = true;
                                Monitor.PulseAll(syncGate);
                            }
                        }
                    };

                    if (canRun != null && !canRun())
                    {
                        result.ErrorCode = OperationCancelled;
                        return result;
                    }
                    proc.Start();
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();

                    if (!proc.WaitForExit(timeoutMs))
                    {
                        try { proc.CancelOutputRead(); } catch { }
                        try { proc.CancelErrorRead(); } catch { }
                        try { proc.Kill(); } catch { }
                        result.Success = false;
                        result.ErrorCode = "TIMEOUT";
                        result.ErrorMessage = "调用 uu-cli.exe 超时";
                        return result;
                    }

                    // Bounded wait for output stream flush: avoids infinite hang if a child
                    // process (e.g. uu.exe launched by `uu-cli.exe --json start`) inherited pipes.
                    int flushBudgetMs = 500;
                    Stopwatch flushSw = Stopwatch.StartNew();
                    lock (syncGate)
                    {
                        while ((!stdoutEof || !stderrEof) && flushSw.ElapsedMilliseconds < flushBudgetMs)
                        {
                            int waitLeft = flushBudgetMs - (int)flushSw.ElapsedMilliseconds;
                            if (waitLeft <= 0) break;
                            Monitor.Wait(syncGate, waitLeft);
                        }
                    }
                    if (!stdoutEof)
                    {
                        try { proc.CancelOutputRead(); } catch { }
                    }
                    if (!stderrEof)
                    {
                        try { proc.CancelErrorRead(); } catch { }
                    }

                    string outputText;
                    string errText;
                    lock (syncGate)
                    {
                        outputText = stdout.ToString().Trim();
                        errText = stderr.ToString().Trim();
                    }
                    if (string.IsNullOrEmpty(outputText))
                    {
                        result.Success = false;
                        result.ErrorCode = "EMPTY_OUTPUT";
                        result.ErrorMessage = string.IsNullOrEmpty(errText) ? "uu-cli.exe 无输出" : errText;
                        return result;
                    }

                    int jsonStart = outputText.IndexOf('{');
                    int jsonEnd = outputText.LastIndexOf('}');
                    if (jsonStart >= 0 && jsonEnd > jsonStart)
                    {
                        outputText = outputText.Substring(jsonStart, jsonEnd - jsonStart + 1);
                    }

                    JavaScriptSerializer serializer = new JavaScriptSerializer();
                    serializer.MaxJsonLength = 10 * 1024 * 1024;
                    Dictionary<string, object> root = serializer.Deserialize<Dictionary<string, object>>(outputText);
                    if (root == null)
                    {
                        result.Success = false;
                        result.ErrorCode = "PARSE_ERROR";
                        result.ErrorMessage = "无法解析 uu-cli 返回的 JSON";
                        return result;
                    }

                    result.Success = GetBool(root, "success");
                    if (result.Success)
                    {
                        object dataObj;
                        if (root.TryGetValue("data", out dataObj))
                        {
                            result.Data = dataObj as Dictionary<string, object>;
                        }
                    }
                    else
                    {
                        object errObj;
                        if (root.TryGetValue("error", out errObj))
                        {
                            Dictionary<string, object> errDict = errObj as Dictionary<string, object>;
                            if (errDict != null)
                            {
                                result.ErrorCode = GetString(errDict, "code");
                                result.ErrorMessage = GetString(errDict, "message");
                            }
                        }
                        if (string.IsNullOrEmpty(result.ErrorCode))
                        {
                            result.ErrorCode = "UNKNOWN_ERROR";
                            result.ErrorMessage = "UU 命令执行失败";
                        }
                    }
                    return result;
                }
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.ErrorCode = "EXCEPTION";
                result.ErrorMessage = ex.Message;
                return result;
            }
        }

        private bool TryFastFailWhenUuNotRunning<T>(out UuCommandResult<T> fastFail)
        {
            fastFail = null;
            if (string.IsNullOrEmpty(ResolveCliPath()))
            {
                return false;
            }
            string installDir = UuEnvironment.DetectInstallDirectory();
            if (!string.IsNullOrEmpty(installDir) && !UuEnvironment.IsUuRunningFast())
            {
                UuCommandResult<T> res = new UuCommandResult<T>();
                res.Success = false;
                res.ErrorCode = "UU_NOT_RUNNING";
                res.ErrorMessage = "UU 加速器未运行，请先启动 UU 加速器";
                fastFail = res;
                return true;
            }
            return false;
        }

        private static string EscapeArg(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return "";
            }
            return value.Replace("\"", "\\\"");
        }

        private static string GetString(Dictionary<string, object> dict, string key)
        {
            object val;
            if (dict != null && dict.TryGetValue(key, out val) && val != null)
            {
                return Convert.ToString(val);
            }
            return "";
        }

        private static string GetFirstString(Dictionary<string, object> dict, params string[] keys)
        {
            if (dict == null || keys == null)
            {
                return "";
            }
            for (int i = 0; i < keys.Length; i++)
            {
                object val;
                if (dict.TryGetValue(keys[i], out val) && val != null)
                {
                    string s = Convert.ToString(val);
                    if (!string.IsNullOrEmpty(s))
                    {
                        return s;
                    }
                }
            }
            return "";
        }

        private static bool GetBool(Dictionary<string, object> dict, string key)
        {
            object val;
            if (dict != null && dict.TryGetValue(key, out val) && val != null)
            {
                try { return Convert.ToBoolean(val); } catch { }
            }
            return false;
        }

        private static bool GetFirstBool(Dictionary<string, object> dict, params string[] keys)
        {
            if (dict == null || keys == null)
            {
                return false;
            }
            for (int i = 0; i < keys.Length; i++)
            {
                object val;
                if (dict.TryGetValue(keys[i], out val) && val != null)
                {
                    try { return Convert.ToBoolean(val); } catch { }
                }
            }
            return false;
        }

        private static int GetInt(Dictionary<string, object> dict, string key, int defaultValue = 0)
        {
            object val;
            if (dict != null && dict.TryGetValue(key, out val) && val != null)
            {
                try { return Convert.ToInt32(val); } catch { }
            }
            return defaultValue;
        }

        private static int GetFirstInt(Dictionary<string, object> dict, int defaultValue, params string[] keys)
        {
            if (dict == null || keys == null)
            {
                return defaultValue;
            }
            for (int i = 0; i < keys.Length; i++)
            {
                object val;
                if (dict.TryGetValue(keys[i], out val) && val != null)
                {
                    try { return Convert.ToInt32(val); } catch { }
                }
            }
            return defaultValue;
        }

        private static double GetDouble(Dictionary<string, object> dict, string key, double defaultValue = 0)
        {
            object val;
            if (dict != null && dict.TryGetValue(key, out val) && val != null)
            {
                try { return Convert.ToDouble(val); } catch { }
            }
            return defaultValue;
        }

        private static double GetFirstDouble(Dictionary<string, object> dict, double defaultValue, params string[] keys)
        {
            if (dict == null || keys == null)
            {
                return defaultValue;
            }
            for (int i = 0; i < keys.Length; i++)
            {
                object val;
                if (dict.TryGetValue(keys[i], out val) && val != null)
                {
                    try { return Convert.ToDouble(val); } catch { }
                }
            }
            return defaultValue;
        }

        private static ArrayList GetArray(Dictionary<string, object> dict, string key)
        {
            object val;
            if (dict != null && dict.TryGetValue(key, out val) && val != null)
            {
                return val as ArrayList;
            }
            return null;
        }
    }
}
