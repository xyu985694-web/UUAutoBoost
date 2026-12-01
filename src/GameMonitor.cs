using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace UUAutoBoost
{
    public class GameMonitor
    {
        private static readonly TimeSpan StartConfirmationTime = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan StartRetryDelay = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan BusyRetryDelay = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan StopRetryDelay = TimeSpan.FromSeconds(5);
        private const double VisibleDoctorIntervalSeconds = 25.0;
        private const double HiddenDoctorIntervalSeconds = 60.0;
        private const double HiddenStatusKeepaliveSeconds = 45.0;

        private sealed class BoostSession
        {
            public bool ManagedByApp;
            public bool HasRun;
            public bool StartSuppressed;
            public DateTime? ConfirmStartUntil;
            public DateTime? ExitDetectedAt;
            public DateTime? StartRetryAt;
            public DateTime? StopRetryAt;
            public GameBoostPhase Phase;
            public string Message;
            public string LastFailureReason;

            public void ClearOwnership()
            {
                ManagedByApp = false;
                HasRun = false;
                ConfirmStartUntil = null;
                ExitDetectedAt = null;
                StopRetryAt = null;
            }
        }

        private readonly AppConfig _config;
        private readonly UuCliClient _client;
        private readonly Dictionary<string, GameRuntimeState> _states = new Dictionary<string, GameRuntimeState>();
        private readonly Dictionary<string, BoostSession> _sessions = new Dictionary<string, BoostSession>(StringComparer.Ordinal);
        private readonly object _stateLock = new object();
        private readonly SemaphoreSlim _tickLock = new SemaphoreSlim(1, 1);
        private CancellationTokenSource _cts;
        private DateTime _lastDoctorCheck = DateTime.MinValue;
        private DateTime _lastStatusCheck = DateTime.MinValue;
        private int _pendingForceRefresh;

        public volatile bool UiVisible;

        public UuDoctorInfo LastDoctorInfo { get; private set; }
        public UuStatusSummary LastStatusSummary { get; private set; }
        public string LastDoctorError { get; private set; }

        public event Action<string> LogAdded;
        public event Action StateChanged;

        public GameMonitor(AppConfig config, UuCliClient client)
        {
            _config = config;
            _client = client;
            LastDoctorError = "";
        }

        public void Start()
        {
            if (_cts != null)
            {
                return;
            }
            _cts = new CancellationTokenSource();
            CancellationToken token = _cts.Token;
            Task.Run(delegate { return RunLoopAsync(token); });
            EmitLog("监控服务已启动");
        }

        public void Stop()
        {
            if (_cts != null)
            {
                _cts.Cancel();
                _cts = null;
            }
        }

        public GameRuntimeState GetState(string ruleId)
        {
            lock (_stateLock)
            {
                GameRuntimeState state;
                return _states.TryGetValue(ruleId, out state) ? state : new GameRuntimeState { RuleId = ruleId };
            }
        }

        public int GetActiveBoostCount()
        {
            UuStatusSummary status = LastStatusSummary;
            return status == null ? 0 : status.Count;
        }

        public async Task ForceRefreshAsync()
        {
            Interlocked.Exchange(ref _pendingForceRefresh, 1);
            if (!await _tickLock.WaitAsync(0))
            {
                await _tickLock.WaitAsync();
                try
                {
                    if (Interlocked.Exchange(ref _pendingForceRefresh, 0) == 1)
                    {
                        await ExecuteTickCoreAsync(true, CancellationToken.None);
                    }
                }
                finally
                {
                    _tickLock.Release();
                }
                return;
            }

            try
            {
                do
                {
                    Interlocked.Exchange(ref _pendingForceRefresh, 0);
                    await ExecuteTickCoreAsync(true, CancellationToken.None);
                }
                while (Interlocked.Exchange(ref _pendingForceRefresh, 0) == 1);
            }
            finally
            {
                _tickLock.Release();
            }
        }

        public async Task ManualStartRuleAsync(GameRule rule)
        {
            if (rule == null)
            {
                return;
            }

            string ruleId = rule.Id;
            await _tickLock.WaitAsync();
            try
            {
                rule = SnapshotRules().Find(r => r.Id == ruleId);
                if (rule == null || string.IsNullOrWhiteSpace(rule.UuGameId))
                {
                    return;
                }

                string gameId = rule.UuGameId;
                BoostSession session = GetSession(gameId);
                Action publish = delegate { PublishManualState(gameId, session); };
                if (!await EnsureUuReadyAsync(session, rule.DisplayName, publish, null, CancellationToken.None))
                {
                    return;
                }
                if (!await RefreshStatusOnlyAsync())
                {
                    session.Message = "无法确认 UU 加速状态，请稍后重试";
                    publish();
                    return;
                }
                if (GetActiveBooster(gameId) != null)
                {
                    session.Phase = GameBoostPhase.Boosting;
                    session.Message = "已在加速";
                    publish();
                    return;
                }

                session.Phase = GameBoostPhase.StartingBoost;
                session.Message = "正在手动启动加速...";
                publish();
                EmitLog(string.Format("手动启动加速：{0} (ID: {1})", rule.DisplayName, gameId));
                UuCommandResult<string> result = await _client.StartBoostAsync(gameId, rule.ZoneId, rule.ServerId);
                if (result.Success)
                {
                    HashSet<string> processes = ProcessScanner.GetRunningProcessNames();
                    bool running = SnapshotRules().Any(r => r.UuGameId == gameId && MatchesProcess(r, processes));
                    RecordStarted(session, running);
                    EmitLog(string.Format("已触发 {0} 的加速", rule.DisplayName));
                    if (await RefreshStatusOnlyAsync())
                    {
                        UuBoosterStatus booster = GetActiveBooster(gameId);
                        if (booster != null)
                        {
                            session.ConfirmStartUntil = null;
                            session.Phase = GameBoostPhase.Boosting;
                            session.Message = FormatBoostMetrics(booster, "加速中");
                        }
                    }
                }
                else
                {
                    session.Phase = GameBoostPhase.Idle;
                    session.Message = FormatShortError(result.ErrorCode, result.ErrorMessage);
                    EmitLog(string.Format("启动 {0} 加速失败：[{1}] {2}", rule.DisplayName, result.ErrorCode, result.ErrorMessage));
                }
                publish();
            }
            finally
            {
                _tickLock.Release();
            }
        }

        public async Task ManualStopRuleAsync(GameRule rule)
        {
            if (rule == null)
            {
                return;
            }

            string ruleId = rule.Id;
            await _tickLock.WaitAsync();
            try
            {
                rule = SnapshotRules().Find(r => r.Id == ruleId);
                if (rule == null || string.IsNullOrWhiteSpace(rule.UuGameId))
                {
                    return;
                }

                string gameId = rule.UuGameId;
                BoostSession session = GetSession(gameId);
                EmitLog(string.Format("手动停止加速：{0} (ID: {1})", rule.DisplayName, gameId));
                UuCommandResult<string> result = await _client.StopBoostAsync(gameId);
                if (StopSucceeded(result))
                {
                    RecordManualStop(gameId);
                    EmitLog(string.Format("已停止 {0} 的加速", rule.DisplayName));
                    await RefreshStatusOnlyAsync();
                }
                else
                {
                    session.Message = FormatShortError(result.ErrorCode, result.ErrorMessage);
                    EmitLog(string.Format("停止 {0} 加速失败：[{1}] {2}", rule.DisplayName, result.ErrorCode, result.ErrorMessage));
                }
                PublishManualState(gameId, session);
            }
            finally
            {
                _tickLock.Release();
            }
        }

        public async Task StopAllBoostsAsync()
        {
            await _tickLock.WaitAsync();
            try
            {
                EmitLog("正在停止所有 UU 游戏加速...");
                UuCommandResult<string> result = await _client.StopBoostAsync("");
                if (StopSucceeded(result))
                {
                    RecordManualStop(null);
                    EmitLog("已停止所有游戏的 UU 加速");
                    await RefreshStatusOnlyAsync();
                    HashSet<string> running = ProcessScanner.GetRunningProcessNames();
                    foreach (IGrouping<string, GameRule> group in GroupRules(SnapshotRules()))
                    {
                        PublishRuleViews(group, running, GetSession(group.Key), null);
                    }
                }
                else
                {
                    EmitLog(string.Format("停止所有加速失败：[{0}] {1}", result.ErrorCode, result.ErrorMessage));
                }
                RaiseStateChanged();
            }
            finally
            {
                _tickLock.Release();
            }
        }

        private void RecordManualStop(string gameId)
        {
            HashSet<string> running = ProcessScanner.GetRunningProcessNames();
            foreach (IGrouping<string, GameRule> group in GroupRules(SnapshotRules()))
            {
                if (gameId != null && group.Key != gameId)
                {
                    continue;
                }
                BoostSession session = GetSession(group.Key);
                session.ClearOwnership();
                session.StartSuppressed = group.Any(r => r.Enabled && MatchesProcess(r, running));
                session.StartRetryAt = null;
                session.LastFailureReason = null;
                session.Phase = GameBoostPhase.Idle;
                session.Message = session.StartSuppressed ? "已手动停止，本次运行不再自动加速" : "已停止加速";
            }
        }

        private static bool StopSucceeded(UuCommandResult<string> result)
        {
            return result.Success || result.ErrorCode == "NOT_ACCELERATING";
        }

        private static void RecordStarted(BoostSession session, bool running)
        {
            session.ClearOwnership();
            session.ManagedByApp = true;
            session.HasRun = running;
            session.StartSuppressed = false;
            session.StartRetryAt = null;
            session.LastFailureReason = null;
            session.ConfirmStartUntil = DateTime.UtcNow + StartConfirmationTime;
            session.Phase = GameBoostPhase.StartingBoost;
            session.Message = "已触发加速，正在连接节点...";
        }

        private async Task RunLoopAsync(CancellationToken token)
        {
            await TickOnceAsync(true, token);
            while (!token.IsCancellationRequested)
            {
                int interval = Math.Max(1, Math.Min(60, _config.PollIntervalSeconds));
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(interval), token);
                }
                catch (TaskCanceledException)
                {
                    break;
                }
                await TickOnceAsync(false, token);
            }
        }

        private async Task TickOnceAsync(bool forceDoctor, CancellationToken token)
        {
            if (token.IsCancellationRequested || !await _tickLock.WaitAsync(0))
            {
                return;
            }

            try
            {
                bool force = forceDoctor || (Interlocked.Exchange(ref _pendingForceRefresh, 0) == 1);
                await ExecuteTickCoreAsync(force, token);
                while (!token.IsCancellationRequested && Interlocked.Exchange(ref _pendingForceRefresh, 0) == 1)
                {
                    await ExecuteTickCoreAsync(true, token);
                }
            }
            finally
            {
                _tickLock.Release();
            }
        }

        private async Task ExecuteTickCoreAsync(bool forceDoctor, CancellationToken token)
        {
            try
            {
                List<GameRule> rules = SnapshotRules();
                ILookup<string, GameRule> groups = GroupRules(rules);
                HashSet<string> running = rules.Count == 0 ? null : ProcessScanner.GetRunningProcessNames();

                lock (_stateLock)
                {
                    if (_states.Count > rules.Count || (_states.Count != 0 && forceDoctor))
                    {
                        HashSet<string> currentIds = new HashSet<string>(rules.Select(r => r.Id));
                        foreach (string id in _states.Keys.Where(id => !currentIds.Contains(id)).ToList())
                        {
                            _states.Remove(id);
                        }
                    }
                }

                foreach (string removedId in _sessions.Keys.Where(id => !groups.Contains(id)).ToList())
                {
                    _sessions.Remove(removedId);
                }

                DateTime now = DateTime.UtcNow;
                bool uiOpen = UiVisible;
                bool anyEnabledRunning = rules.Any(r => r.Enabled && MatchesProcess(r, running));
                bool trackingBoost = _sessions.Values.Any(s => s.ManagedByApp) || GetActiveBoostCount() > 0;

                double doctorInterval = uiOpen ? VisibleDoctorIntervalSeconds : HiddenDoctorIntervalSeconds;
                bool needDoctor = forceDoctor
                    || ((uiOpen || anyEnabledRunning || trackingBoost) && (now - _lastDoctorCheck).TotalSeconds >= doctorInterval)
                    || (anyEnabledRunning && !IsUuReady());
                if (needDoctor)
                {
                    await RefreshDoctorOnlyAsync();
                    now = DateTime.UtcNow;
                }

                bool uuReady = IsUuReady();
                bool uuDefinitelyStopped = LastDoctorInfo != null
                    && (LastDoctorInfo.Status == "not_running" || LastDoctorInfo.Status == "not_installed");

                bool statusFresh = false;
                bool statusQueryFailed = false;

                if (!uuReady)
                {
                    LastStatusSummary = null;
                    if (uuDefinitelyStopped)
                    {
                        foreach (BoostSession s in _sessions.Values)
                        {
                            s.ClearOwnership();
                        }
                    }
                }
                else
                {
                    UuStatusSummary prevStatus = LastStatusSummary;
                    bool needsImmediateStatus = forceDoctor || prevStatus == null;

                    if (!needsImmediateStatus)
                    {
                        if (uiOpen)
                        {
                            needsImmediateStatus = anyEnabledRunning || trackingBoost || prevStatus.IsBoosting;
                        }
                        else
                        {
                            needsImmediateStatus = NeedsHiddenStatusPoll(groups, running, now)
                                || ((anyEnabledRunning || trackingBoost || prevStatus.IsBoosting)
                                    && (now - _lastStatusCheck).TotalSeconds >= HiddenStatusKeepaliveSeconds);
                        }
                    }

                    if (needsImmediateStatus)
                    {
                        statusFresh = await RefreshStatusOnlyAsync();
                        statusQueryFailed = !statusFresh;
                        if (statusQueryFailed && !needDoctor)
                        {
                            // Cached doctor state may have gone stale (e.g. UU was closed within the
                            // last 60s window). Re-check doctor immediately so we can auto-start UU now.
                            await RefreshDoctorOnlyAsync();
                            uuReady = IsUuReady();
                            if (!uuReady)
                            {
                                LastStatusSummary = null;
                                uuDefinitelyStopped = LastDoctorInfo != null
                                    && (LastDoctorInfo.Status == "not_running" || LastDoctorInfo.Status == "not_installed");
                                if (uuDefinitelyStopped)
                                {
                                    foreach (BoostSession s in _sessions.Values)
                                    {
                                        s.ClearOwnership();
                                    }
                                }
                            }
                        }
                    }
                }

                bool statusReliable = statusFresh || (uuReady && !statusQueryFailed && LastStatusSummary != null);

                foreach (IGrouping<string, GameRule> group in groups)
                {
                    if (token.IsCancellationRequested)
                    {
                        break;
                    }
                    if (string.IsNullOrWhiteSpace(group.Key))
                    {
                        PublishRuleViews(group, running, new BoostSession { Message = "未配置 UU 游戏 ID" }, null);
                        continue;
                    }

                    BoostSession session = GetSession(group.Key);
                    await UpdateSessionAsync(group, running, session, statusFresh, statusReliable, token);
                    PublishRuleViews(group, running, session, GetActiveBooster(group.Key));
                }
                RaiseStateChanged();
            }
            catch (Exception ex)
            {
                EmitLog(string.Format("监控循环异常：{0}", ex.Message));
            }
        }

        /// <summary>
        /// When hidden in the tray, avoid spawning uu-cli.exe every 3 seconds during normal gameplay.
        /// Only query immediately when a game needs starting/confirming or its exit delay has elapsed.
        /// </summary>
        private bool NeedsHiddenStatusPoll(ILookup<string, GameRule> groups, HashSet<string> running, DateTime now)
        {
            if (!_config.MonitoringEnabled)
            {
                return false;
            }

            foreach (IGrouping<string, GameRule> group in groups)
            {
                if (string.IsNullOrWhiteSpace(group.Key))
                {
                    continue;
                }

                BoostSession session;
                _sessions.TryGetValue(group.Key, out session);
                UuBoosterStatus cachedBooster = GetActiveBooster(group.Key);
                bool anyEnabledMatch = group.Any(r => r.Enabled && MatchesProcess(r, running));
                bool anyMatch = group.Any(r => MatchesProcess(r, running));

                if (session != null && session.ConfirmStartUntil > now)
                {
                    return true;
                }

                if (anyEnabledMatch && cachedBooster == null)
                {
                    bool suppressed = session != null && session.StartSuppressed;
                    bool coolingDown = session != null && session.StartRetryAt > now;
                    if (!suppressed && !coolingDown)
                    {
                        return true;
                    }
                }

                if (!anyMatch && session != null && session.ManagedByApp && session.HasRun && _config.AutoStopOnExit && cachedBooster != null)
                {
                    if (session.ExitDetectedAt.HasValue)
                    {
                        double elapsed = (now - session.ExitDetectedAt.Value).TotalSeconds;
                        if (elapsed >= _config.ExitDelaySeconds && !(session.StopRetryAt > now))
                        {
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        private async Task UpdateSessionAsync(IGrouping<string, GameRule> rules, HashSet<string> processes,
            BoostSession session, bool statusFresh, bool statusReliable, CancellationToken token)
        {
            string gameId = rules.Key;
            GameRule startRule = rules.FirstOrDefault(r => r.Enabled && MatchesProcess(r, processes));
            bool running = rules.Any(r => MatchesProcess(r, processes));
            UuBoosterStatus booster = GetActiveBooster(gameId);
            DateTime now = DateTime.UtcNow;

            if (running)
            {
                session.ExitDetectedAt = null;
                session.StopRetryAt = null;
                session.HasRun |= session.ManagedByApp;
            }
            else
            {
                session.StartSuppressed = false;
                session.StartRetryAt = null;
                session.LastFailureReason = null;
            }

            if (statusFresh)
            {
                if (booster != null)
                {
                    session.ConfirmStartUntil = null;
                    session.StartRetryAt = null;
                    session.LastFailureReason = null;
                }
                else if (!(session.ConfirmStartUntil > now))
                {
                    session.ClearOwnership();
                }
            }

            session.Phase = booster == null ? GameBoostPhase.Idle : GameBoostPhase.Boosting;
            session.Message = booster == null ? "等待游戏启动" :
                FormatBoostMetrics(booster, session.ManagedByApp ? "加速中" : "加速中 (手动)");

            if (!_config.MonitoringEnabled || !rules.Any(r => r.Enabled))
            {
                session.ExitDetectedAt = null;
                session.StopRetryAt = null;
                return;
            }

            if (booster != null && statusReliable)
            {
                if (!running && session.ManagedByApp && session.HasRun && _config.AutoStopOnExit)
                {
                    await StopAfterExitAsync(gameId, rules.First(r => r.Enabled).DisplayName, session, now, token);
                }
                else if (!_config.AutoStopOnExit)
                {
                    session.ExitDetectedAt = null;
                    session.StopRetryAt = null;
                }
                return;
            }
            if (session.StartSuppressed)
            {
                session.Message = "已手动停止，本次运行不再自动加速";
                return;
            }
            if (session.ConfirmStartUntil > now)
            {
                session.Phase = GameBoostPhase.StartingBoost;
                session.Message = "已触发加速，正在连接节点...";
                return;
            }
            if (IsUuReady() && !statusReliable && (startRule != null || session.ManagedByApp))
            {
                session.Message = "无法确认 UU 加速状态，等待下次检查";
                return;
            }
            if (startRule == null)
            {
                return;
            }
            if (session.StartRetryAt > now)
            {
                int remaining = (int)Math.Ceiling((session.StartRetryAt.Value - now).TotalSeconds);
                session.Phase = GameBoostPhase.Cooldown;
                string reason = string.IsNullOrEmpty(session.LastFailureReason) ? "上次加速失败" : session.LastFailureReason;
                session.Message = string.Format("{0}（{1}s 后重试）", reason, remaining);
                return;
            }
            await StartForProcessAsync(startRule, session, rules, processes, token);
        }

        private async Task StartForProcessAsync(GameRule rule, BoostSession session, IEnumerable<GameRule> rules,
            HashSet<string> processes, CancellationToken token)
        {
            Func<bool> canStart = delegate { return CanStartAutomatically(rule, token); };
            Action publish = delegate
            {
                PublishRuleViews(rules, processes, session, GetActiveBooster(rule.UuGameId));
                RaiseStateChanged();
            };

            string matched = FindMatchedProcess(rule, processes);
            EmitLog(string.Format("检测到游戏进程 {0}.exe，准备加速 {1}...", matched, rule.DisplayName));
            if (!await EnsureUuReadyAsync(session, rule.DisplayName, publish, canStart, token))
            {
                if (canStart())
                {
                    session.LastFailureReason = session.Message;
                    session.StartRetryAt = DateTime.UtcNow + StartRetryDelay;
                    session.Phase = GameBoostPhase.Cooldown;
                }
                else
                {
                    session.Phase = GameBoostPhase.Idle;
                    session.Message = "等待游戏启动";
                }
                return;
            }

            if (!canStart())
            {
                session.Phase = GameBoostPhase.Idle;
                session.Message = "等待游戏启动";
                return;
            }
            if (!await RefreshStatusOnlyAsync())
            {
                session.Phase = GameBoostPhase.Idle;
                session.Message = "无法确认 UU 加速状态，等待下次检查";
                return;
            }

            UuBoosterStatus booster = GetActiveBooster(rule.UuGameId);
            if (booster != null)
            {
                session.ConfirmStartUntil = null;
                session.Phase = GameBoostPhase.Boosting;
                session.Message = FormatBoostMetrics(booster, session.ManagedByApp ? "加速中" : "加速中 (手动)");
                return;
            }

            session.Phase = GameBoostPhase.StartingBoost;
            session.Message = "正在启动 UU 加速...";
            publish();
            UuCommandResult<string> result = await _client.StartBoostAsync(rule.UuGameId, rule.ZoneId, rule.ServerId, canStart);
            if (result.Success)
            {
                RecordStarted(session, true);
                EmitLog(string.Format("已自动触发 {0} 的 UU 加速", rule.DisplayName));
            }
            else if (result.ErrorCode == UuCliClient.OperationCancelled)
            {
                session.Phase = GameBoostPhase.Idle;
                session.Message = "等待游戏启动";
            }
            else
            {
                bool isBusy = IsUuBusyError(result.ErrorCode, result.ErrorMessage);
                TimeSpan retryDelay = isBusy ? BusyRetryDelay : StartRetryDelay;
                int retrySeconds = (int)retryDelay.TotalSeconds;
                string shortErr = FormatShortError(result.ErrorCode, result.ErrorMessage);
                session.LastFailureReason = shortErr;
                session.StartRetryAt = DateTime.UtcNow + retryDelay;
                session.Phase = GameBoostPhase.Cooldown;
                session.Message = string.Format("{0}（{1}s 后重试）", shortErr, retrySeconds);
                EmitLog(string.Format("启动 {0} 加速失败：{1}（{2} 秒后重试）", rule.DisplayName, shortErr, retrySeconds));
            }
        }

        private async Task StopAfterExitAsync(string gameId, string gameName, BoostSession session,
            DateTime now, CancellationToken token)
        {
            int delay = _config.ExitDelaySeconds;
            if (!session.ExitDetectedAt.HasValue)
            {
                session.ExitDetectedAt = now;
                if (delay > 0)
                {
                    EmitLog(string.Format("检测到 {0} 已退出，将在 {1} 秒后自动停止加速", gameName, delay));
                }
            }

            session.Phase = GameBoostPhase.ExitPending;
            int remaining = (int)Math.Ceiling(delay - (now - session.ExitDetectedAt.Value).TotalSeconds);
            if (remaining > 0)
            {
                session.Message = string.Format("游戏已退出，{0}s 后自动停止加速", remaining);
                return;
            }
            if (session.StopRetryAt > now)
            {
                int retryIn = (int)Math.Ceiling((session.StopRetryAt.Value - now).TotalSeconds);
                session.Message = string.Format("停止失败，{0}s 后重试", retryIn);
                return;
            }

            session.Message = "正在自动停止加速...";
            UuCommandResult<string> result = await _client.StopBoostAsync(gameId, delegate { return CanStopAutomatically(gameId, token); });
            if (StopSucceeded(result))
            {
                session.ClearOwnership();
                session.Phase = GameBoostPhase.Idle;
                session.Message = "等待游戏启动";
                EmitLog(string.Format("已自动停止 {0} 的 UU 加速", gameName));
                await RefreshStatusOnlyAsync();
            }
            else if (result.ErrorCode == UuCliClient.OperationCancelled)
            {
                session.ExitDetectedAt = null;
                session.StopRetryAt = null;
                session.Phase = GameBoostPhase.Boosting;
                session.Message = FormatBoostMetrics(GetActiveBooster(gameId), "加速中");
            }
            else
            {
                session.StopRetryAt = DateTime.UtcNow + StopRetryDelay;
                session.Message = "停止失败，等待重试 · " + FormatShortError(result.ErrorCode, result.ErrorMessage);
                EmitLog(string.Format("自动停止 {0} 加速失败：[{1}] {2}（5 秒后可重试）", gameName, result.ErrorCode, result.ErrorMessage));
            }
        }

        private bool CanStartAutomatically(GameRule rule, CancellationToken token)
        {
            if (token.IsCancellationRequested || !_config.MonitoringEnabled)
            {
                return false;
            }
            GameRule current = SnapshotRules().Find(r => r.Id == rule.Id && r.Enabled && r.UuGameId == rule.UuGameId
                && r.ZoneId == rule.ZoneId && r.ServerId == rule.ServerId);
            return current != null && MatchesProcess(current, ProcessScanner.GetRunningProcessNames())
                && _config.MonitoringEnabled && !token.IsCancellationRequested;
        }

        private bool CanStopAutomatically(string gameId, CancellationToken token)
        {
            if (token.IsCancellationRequested || !_config.MonitoringEnabled || !_config.AutoStopOnExit)
            {
                return false;
            }
            List<GameRule> rules = SnapshotRules().FindAll(r => r.UuGameId == gameId);
            HashSet<string> running = ProcessScanner.GetRunningProcessNames();
            return rules.Any(r => r.Enabled) && !rules.Any(r => MatchesProcess(r, running))
                && _config.MonitoringEnabled && _config.AutoStopOnExit && !token.IsCancellationRequested;
        }

        private async Task<bool> EnsureUuReadyAsync(BoostSession session, string gameName, Action publish,
            Func<bool> canRun, CancellationToken token)
        {
            await RefreshDoctorOnlyAsync();
            if (canRun != null && !canRun())
            {
                return false;
            }
            if (IsUuReady())
            {
                return true;
            }

            string status = LastDoctorInfo == null ? "" : LastDoctorInfo.Status;
            if (status == "not_running" && _config.AutoStartUu)
            {
                session.Phase = GameBoostPhase.StartingUu;
                session.Message = "正在自动启动 UU 加速器...";
                publish();
                EmitLog("UU 加速器未运行，正在自动启动 UU...");
                Func<bool> canLaunch = delegate { return _config.AutoStartUu && (canRun == null || canRun()); };
                UuCommandResult<string> result = await _client.StartUuClientAsync(canLaunch);
                if (result.ErrorCode == UuCliClient.OperationCancelled)
                {
                    session.Phase = GameBoostPhase.Idle;
                    session.Message = "未启动 UU 加速器";
                    publish();
                    return false;
                }

                bool launchedDespiteTimeout = !result.Success
                    && result.ErrorCode == "TIMEOUT"
                    && UuEnvironment.IsUuRunningFast();

                if (!result.Success && !launchedDespiteTimeout)
                {
                    session.Phase = GameBoostPhase.Idle;
                    session.Message = FormatShortError(result.ErrorCode, result.ErrorMessage);
                    EmitLog(string.Format("启动 UU 加速器失败：[{0}] {1}", result.ErrorCode, session.Message));
                    publish();
                    return false;
                }

                if (await WaitForUuServiceReadyAsync(session, publish, canRun, token, 60))
                {
                    EmitLog("UU 加速器已启动并就绪");
                    return true;
                }
                if (canRun != null && !canRun())
                {
                    return false;
                }
                session.Message = "UU 启动等待超时，稍后重试";
            }
            else if (status == "service_unavailable")
            {
                session.Phase = GameBoostPhase.StartingUu;
                session.Message = "UU 正在初始化服务，请稍候...";
                publish();
                if (await WaitForUuServiceReadyAsync(session, publish, canRun, token, 35))
                {
                    EmitLog("UU 加速器服务已就绪");
                    return true;
                }
                if (canRun != null && !canRun())
                {
                    return false;
                }
                session.Message = "UU 服务暂不可用，等待重试";
            }
            else if (status == "not_running")
            {
                session.Message = "UU 未运行（未开启自动启动）";
            }
            else if (status == "not_installed")
            {
                session.Message = "未检测到 UU 加速器";
            }
            else
            {
                session.Message = string.IsNullOrEmpty(LastDoctorError) ? "无法连接 UU" : LastDoctorError;
            }

            session.Phase = GameBoostPhase.Idle;
            EmitLog(string.Format("暂时无法为 {0} 启动加速：{1}", gameName, session.Message));
            publish();
            return false;
        }

        private async Task<bool> WaitForUuServiceReadyAsync(BoostSession session, Action publish,
            Func<bool> canRun, CancellationToken token, int maxWaitSeconds)
        {
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            bool settledAfterPortOpen = false;
            DateTime lastDoctorProbeUtc = DateTime.MinValue;

            while (sw.Elapsed.TotalSeconds < maxWaitSeconds)
            {
                try { await Task.Delay(1000, token); }
                catch (TaskCanceledException) { return false; }

                if (canRun != null && !canRun())
                {
                    return false;
                }

                HashSet<string> procs = ProcessScanner.GetRunningProcessNames();
                bool updating = procs.Contains("update");
                string nextMsg = updating ? "UU 加速器正在更新，等待就绪..." : "正在等待 UU 服务就绪...";
                if (session.Message != nextMsg)
                {
                    session.Message = nextMsg;
                    publish();
                }

                if (!UuEnvironment.IsMainUuProcessRunning(procs))
                {
                    if (!UuEnvironment.IsUuRunningFast(procs) && !updating && sw.Elapsed.TotalSeconds >= 8.0)
                    {
                        return false;
                    }
                    continue;
                }

                bool? hasPort = UuEnvironment.HasUuClientListeningPort();
                bool shouldProbeDoctor = false;

                if (hasPort.HasValue && hasPort.Value)
                {
                    if (!settledAfterPortOpen)
                    {
                        settledAfterPortOpen = true;
                        try { await Task.Delay(800, token); }
                        catch (TaskCanceledException) { return false; }
                        if (canRun != null && !canRun())
                        {
                            return false;
                        }
                        shouldProbeDoctor = true;
                    }
                    else if ((DateTime.UtcNow - lastDoctorProbeUtc).TotalSeconds >= 3.0)
                    {
                        shouldProbeDoctor = true;
                    }
                }
                else if (sw.Elapsed.TotalSeconds >= 12.0 && (DateTime.UtcNow - lastDoctorProbeUtc).TotalSeconds >= 8.0)
                {
                    shouldProbeDoctor = true;
                }

                if (shouldProbeDoctor)
                {
                    lastDoctorProbeUtc = DateTime.UtcNow;
                    await RefreshDoctorOnlyAsync();
                    if (IsUuReady())
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private bool IsUuReady()
        {
            return LastDoctorInfo != null && LastDoctorInfo.Status == "ready";
        }

        private async Task RefreshDoctorOnlyAsync()
        {
            _lastDoctorCheck = DateTime.UtcNow;
            UuCommandResult<UuDoctorInfo> result = await _client.DoctorAsync();
            LastDoctorInfo = result.Success ? result.Data : null;
            LastDoctorError = LastDoctorInfo == null ? FormatShortError(result.ErrorCode, result.ErrorMessage) : "";
        }

        private async Task<bool> RefreshStatusOnlyAsync()
        {
            _lastStatusCheck = DateTime.UtcNow;
            UuCommandResult<UuStatusSummary> result = await _client.GetStatusAsync();
            if (!result.Success || result.Data == null)
            {
                return false;
            }
            LastStatusSummary = result.Data;
            return true;
        }

        private UuBoosterStatus GetActiveBooster(string gameId)
        {
            UuStatusSummary summary = LastStatusSummary;
            return summary == null ? null : summary.Boosters.FirstOrDefault(b => b.GameId == gameId
                && (b.Status == "boosting" || b.Status == "starting"));
        }

        private List<GameRule> SnapshotRules()
        {
            lock (_config.Games)
            {
                return _config.Games.Where(r => r != null).Select(r => r.Copy()).ToList();
            }
        }

        private static ILookup<string, GameRule> GroupRules(List<GameRule> rules)
        {
            return rules.ToLookup(r => r.UuGameId ?? "");
        }

        private BoostSession GetSession(string gameId)
        {
            BoostSession session;
            if (!_sessions.TryGetValue(gameId, out session))
            {
                session = new BoostSession();
                _sessions.Add(gameId, session);
            }
            return session;
        }

        private void PublishManualState(string gameId, BoostSession session)
        {
            IEnumerable<GameRule> rules = GroupRules(SnapshotRules())[gameId];
            UuBoosterStatus booster = session.Phase == GameBoostPhase.Idle ? null : GetActiveBooster(gameId);
            PublishRuleViews(rules, ProcessScanner.GetRunningProcessNames(), session, booster, true);
            RaiseStateChanged();
        }

        private void PublishRuleViews(IEnumerable<GameRule> rules, HashSet<string> processes,
            BoostSession session, UuBoosterStatus booster, bool manualAction = false)
        {
            lock (_stateLock)
            {
                foreach (GameRule rule in rules)
                {
                    string matched = FindMatchedProcess(rule, processes);
                    GameRuntimeState state = new GameRuntimeState
                    {
                        RuleId = rule.Id,
                        MatchedProcess = matched,
                        ProcessRunning = matched.Length > 0,
                        ManagedByApp = session.ManagedByApp,
                        ExitDetectedAt = session.ExitDetectedAt,
                        CooldownUntil = session.StartRetryAt,
                        Phase = session.Phase,
                        StatusMessage = session.Message
                    };

                    if (booster != null)
                    {
                        state.NodeName = booster.NodeName;
                        state.RegionName = booster.RegionName;
                        state.Ping = booster.Ping;
                        state.PacketLoss = booster.PacketLoss;
                    }
                    if (!rule.Enabled)
                    {
                        state.Phase = booster == null ? GameBoostPhase.Idle : GameBoostPhase.Boosting;
                        state.StatusMessage = booster == null ? "规则已禁用" : FormatBoostMetrics(booster, "加速中 (规则已禁用)");
                    }
                    else if (!_config.MonitoringEnabled &&
                        !(manualAction && (session.Phase == GameBoostPhase.StartingBoost || session.Phase == GameBoostPhase.StartingUu)))
                    {
                        state.Phase = booster == null ? GameBoostPhase.Idle : GameBoostPhase.Boosting;
                        state.StatusMessage = booster == null ? "监控已暂停" : FormatBoostMetrics(booster, "加速中 (监控已暂停)");
                    }

                    _states[rule.Id] = state;
                }
            }
        }

        private static bool MatchesProcess(GameRule rule, HashSet<string> processes)
        {
            return FindMatchedProcess(rule, processes).Length > 0;
        }

        private static string FindMatchedProcess(GameRule rule, HashSet<string> runningProcesses)
        {
            return rule == null ? "" : rule.FindRunningProcess(runningProcesses);
        }

        private static string FormatBoostMetrics(UuBoosterStatus booster, string prefix)
        {
            if (booster == null)
            {
                return prefix;
            }
            List<string> parts = new List<string> { prefix };
            if (!string.IsNullOrWhiteSpace(booster.NodeName))
            {
                parts.Add(booster.NodeName);
            }
            if (booster.Ping >= 0)
            {
                parts.Add(string.Format("{0}ms", booster.Ping));
            }
            if (booster.PacketLoss >= 0)
            {
                parts.Add(string.Format("丢包 {0:0.#}%", booster.PacketLoss));
            }
            return string.Join(" · ", parts);
        }

        private static bool IsUuBusyError(string code, string message)
        {
            if (code == "UU_BUSY")
            {
                return true;
            }
            if (!string.IsNullOrEmpty(message))
            {
                if (message.IndexOf("UU is busy", StringComparison.OrdinalIgnoreCase) >= 0
                    || message.IndexOf("open dialogs", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static string FormatShortError(string code, string message)
        {
            if (IsUuBusyError(code, message)) return "UU 有弹窗未关闭，请先关闭 UU 弹窗";
            if (code == "UAC_CANCELLED") return "已取消 UAC 授权（建议在设置开启最高权限自启）";
            if (code == "UU_NOT_RUNNING") return "UU 未运行";
            if (code == "UU_NOT_INSTALLED") return "未安装 UU 加速器";
            if (code == "SERVICE_UNAVAILABLE") return "UU 本地服务不可用";
            if (code == "CLI_NOT_FOUND") return "未找到 uu-cli.exe";
            if (!string.IsNullOrWhiteSpace(message)) return message;
            return string.IsNullOrWhiteSpace(code) ? "操作失败" : code;
        }

        private void EmitLog(string text)
        {
            Action<string> handler = LogAdded;
            if (handler != null)
            {
                string line = string.Format("[{0}] {1}", DateTime.Now.ToString("HH:mm:ss"), text);
                handler(line);
            }
        }

        private void RaiseStateChanged()
        {
            Action handler = StateChanged;
            if (handler != null)
            {
                handler();
            }
        }
    }
}
