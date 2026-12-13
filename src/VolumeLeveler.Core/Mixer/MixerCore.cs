using VolumeLeveler.Core.Leveling;
using VolumeLeveler.Core.Model;
using VolumeLeveler.Core.Persistence;

namespace VolumeLeveler.Core.Mixer;

/// <summary>
/// The heart of the app: tracks the audio sessions of one device, groups them by application,
/// runs a <see cref="LevelingChannel"/> per application and writes the resulting volumes.
/// <para>
/// Pure logic over <see cref="IAudioSessionSource"/>/<see cref="IAudioSession"/>; time is passed in
/// explicitly so tests can drive it with a fake clock. Not thread-safe: every member must be
/// called from the same thread (the audio worker).
/// </para>
/// <para>
/// Volume model: each app has one <em>manual volume</em> (the user's slider, the maximum the
/// leveler may use). Each session of the app keeps the <em>ratio</em> it had relative to the
/// loudest session when the app was first seen, so apps whose sessions were set differently in
/// the Windows mixer keep that balance. Session volume = manual × leveling factor × ratio.
/// </para>
/// </summary>
public sealed class MixerCore : IDisposable
{
    /// <summary>How often the session list is re-enumerated even without notifications.</summary>
    public const double RefreshIntervalSeconds = 1.0;

    /// <summary>A session volume that differs from what we wrote by more than this was changed by someone else.</summary>
    public const float ExternalChangeTolerance = 0.005f;

    /// <summary>After an app's stream has stopped (session inactive) this long, its manual volume is restored.</summary>
    public const double InactiveRestoreDelaySeconds = 1.0;

    /// <summary>Journal updates that are not safety-critical are batched for this long.</summary>
    public const double JournalSaveDelaySeconds = 0.5;

    /// <summary>When a journal entry exists, a current volume up to this much above it still counts as our leftover.</summary>
    public const float JournalResidueTolerance = 0.01f;

    /// <summary>A session that failed is ignored for this long before it may be tracked again (prevents retry/log storms).</summary>
    public const double FailedSessionBackoffSeconds = 5.0;

    /// <summary>When leveling stops applying to an app (pause, rule off, excluded, idle), its volume returns over about this long.</summary>
    public const double ReturnSeconds = 1.0;

    private const float Epsilon = 0.0005f;

    private readonly IAudioSessionSource _source;
    private readonly VolumeJournal _journal;
    private readonly Action<string>? _log;
    private readonly string _deviceId;
    private readonly Dictionary<string, TrackedApp> _apps = new(AppKeys.Comparer);
    private readonly Dictionary<string, TrackedSession> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _rememberedGain = new(AppKeys.Comparer);
    private readonly Dictionary<string, double> _failedUntil = new(StringComparer.Ordinal);
    private AppSettings _settings;
    private double _now;
    private double? _lastTick;
    private double _lastRefresh = double.NegativeInfinity;
    private bool _refreshRequested = true;
    private double? _journalDirtySince;
    private double _lastJournalError = double.NegativeInfinity;
    private bool _disposed;

    /// <summary>Kindtools apps that play only short feedback sounds: their sessions are not shown or leveled.</summary>
    public static readonly IReadOnlySet<string> KindtoolsExecutables =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "VolumeLeveler.exe", "QuickPair.exe" };

    /// <summary>Ignored sessions are looked at again after this long (cheap; keeps the code free of a second list).</summary>
    private const double IgnoredSessionRecheckSeconds = 60;

    private static bool IsKindtoolsSession(IAudioSession handle, string? exePath)
    {
        try
        {
            if (handle.ProcessId == Environment.ProcessId) return true;
            string? name = exePath is not null ? Path.GetFileName(exePath) : handle.ProcessName is { } p ? p + ".exe" : null;
            return name is not null && KindtoolsExecutables.Contains(name);
        }
        catch (Exception)
        {
            return false; // the session died meanwhile: the next refresh sorts it out
        }
    }

    public MixerCore(IAudioSessionSource source, AppSettings settings, VolumeJournal journal, Action<string>? log = null)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _journal = journal ?? throw new ArgumentNullException(nameof(journal));
        _settings = (settings ?? throw new ArgumentNullException(nameof(settings))).Sanitized();
        _log = log;
        _deviceId = source.DeviceId ?? "";
    }

    public string DeviceId => _deviceId;

    public AppSettings Settings => _settings;

    /// <summary>Number of tracked sessions (including hidden ones of exited processes).</summary>
    public int SessionCount => _sessions.Count;

    /// <summary>Forces a session re-enumeration on the next tick (e.g. a session was created).</summary>
    public void RequestRefresh() => _refreshRequested = true;

    public void ApplySettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ThrowIfDisposed();
        _settings = settings.Sanitized();
        foreach (var app in _apps.Values.ToList())
        {
            bool wasExcluded = app.Rule.Excluded;
            app.Rule = _settings.RuleFor(app.Key, app.DisplayName);
            app.Parameters = _settings.ParametersFor(app.Rule);
            // A newly excluded app first returns gently to its manual volume (see Tick).
            if (app.Rule.Excluded && !wasExcluded) app.PendingExclusion = app.Factor < 1 - Epsilon;
            if (!app.Rule.Excluded) app.PendingExclusion = false;
            if (app.Rule.Excluded && !wasExcluded && !app.PendingExclusion) RestoreApp(app);
            RemoveAppIfEmpty(app);
        }
    }

    /// <summary>Sets the user's manual volume (the maximum the leveler may use) for an app.</summary>
    public bool SetManualVolume(string appKey, float volume)
    {
        ThrowIfDisposed();
        if (!_apps.TryGetValue(appKey, out var app) || app.Rule.Excluded) return false;
        app.ManualVolume = ClampVolume(volume);
        app.Applied = app.ManualVolume * (float)app.Factor;
        WriteVolumes(app);
        RemoveAppIfEmpty(app);
        return true;
    }

    public bool SetMuted(string appKey, bool muted)
    {
        ThrowIfDisposed();
        if (!_apps.TryGetValue(appKey, out var app) || app.Rule.Excluded) return false;
        foreach (var s in app.Sessions.ToList())
        {
            try
            {
                s.Handle.SetMute(muted);
                s.Muted = muted;
            }
            catch (Exception e)
            {
                SessionFailed(s, e);
            }
        }
        RemoveAppIfEmpty(app);
        return true;
    }

    /// <summary>Runs one leveling step. <paramref name="now"/> is a monotonic time in seconds.</summary>
    public MixerSnapshot Tick(double now)
    {
        ThrowIfDisposed();
        double dt = _lastTick is double last ? Math.Max(0, now - last) : 0;
        _lastTick = now;
        _now = now;

        if (_refreshRequested || now - _lastRefresh >= RefreshIntervalSeconds)
        {
            _refreshRequested = false;
            _lastRefresh = now;
            Refresh();
        }

        foreach (var app in _apps.Values.ToList())
        {
            ReadSessions(app);
            if (RemoveAppIfEmpty(app)) continue;

            if (app.Rule.Excluded && app.PendingExclusion)
            {
                app.IsActive = app.Sessions.Exists(s => s.State == SessionState.Active);
                app.InputPeak = MaxInputPeak(app, out _);
                app.IsLeveling = false;
                DetectExternalChange(app);
                AdvanceReturn(app, dt);
                app.Applied = app.ManualVolume * (float)app.Factor;
                WriteVolumes(app);
                if (app.Factor >= 1)
                {
                    app.PendingExclusion = false;
                    RestoreApp(app);
                }
                RemoveAppIfEmpty(app);
                continue;
            }

            if (app.Rule.Excluded)
            {
                // Never touched — except to undo a reduction an earlier (crashed) run left behind.
                if (_journal.TryGet(_deviceId, app.Key, out _) && now >= app.NextRestoreAttempt)
                {
                    app.NextRestoreAttempt = now + FailedSessionBackoffSeconds;
                    RestoreApp(app);
                }
                if (RemoveAppIfEmpty(app)) continue;
                app.ManualVolume = app.Sessions.Max(s => s.Volume);
                app.Applied = app.ManualVolume;
                app.Factor = 1;
                app.IsLeveling = false;
                app.IsActive = app.Sessions.Exists(s => s.State == SessionState.Active);
                app.InputPeak = MaxInputPeak(app, out _);
                continue;
            }

            DetectExternalChange(app);
            Level(app, dt, now);
            WriteVolumes(app);
            RemoveAppIfEmpty(app);
        }

        SaveJournalIfDue(now);
        return BuildSnapshot();
    }

    /// <summary>
    /// Restores every app to its manual volume and releases all sessions. Used on exit, on device
    /// switch and when the worker shuts down. Safe to call more than once.
    /// </summary>
    public void ReleaseAll()
    {
        foreach (var app in _apps.Values.ToList())
        {
            if (!app.Rule.Excluded || app.PendingExclusion) RestoreApp(app); // instant: exit must not wait
        }
        foreach (var s in _sessions.Values) DisposeQuietly(s.Handle);
        _sessions.Clear();
        _apps.Clear();
        if (_journal.IsDirty) _journal.Save();
        _journalDirtySince = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        ReleaseAll();
        _disposed = true;
    }

    // ---------------------------------------------------------------- session tracking

    private void Refresh()
    {
        IReadOnlyList<IAudioSession> list;
        try
        {
            list = _source.GetSessions();
        }
        catch (Exception e)
        {
            _log?.Invoke($"Session enumeration failed: {e.Message}");
            return;
        }

        foreach (var id in _failedUntil.Where(kv => kv.Value <= _now).Select(kv => kv.Key).ToList())
            _failedUntil.Remove(id);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var created = new List<TrackedApp>();
        foreach (var handle in list)
        {
            string id;
            try
            {
                id = handle.InstanceId;
            }
            catch (Exception)
            {
                DisposeQuietly(handle);
                continue;
            }

            if (!seen.Add(id) || _failedUntil.ContainsKey(id))
            {
                DisposeQuietly(handle); // duplicate within one enumeration, or recently failed
                continue;
            }

            if (_sessions.TryGetValue(id, out var existing))
            {
                if (!ReferenceEquals(existing.Handle, handle)) DisposeQuietly(handle);
                continue;
            }

            if (AddSession(handle, id) is { } newApp) created.Add(newApp);
        }

        foreach (var app in created) InitializeNewApp(app);

        foreach (var s in _sessions.Values.ToList())
        {
            if (!seen.Contains(s.InstanceId))
            {
                RemoveSession(s);
                continue;
            }
            try
            {
                s.ProcessAlive = s.Handle.IsProcessAlive();
            }
            catch (Exception)
            {
                s.ProcessAlive = false;
            }
        }

        foreach (var app in _apps.Values.ToList()) RemoveAppIfEmpty(app);
    }

    /// <summary>Tracks a new session. Returns the app if it was created by this call.</summary>
    private TrackedApp? AddSession(IAudioSession handle, string id)
    {
        string key, displayName;
        string? exePath;
        bool isSystem;
        float volume;
        bool muted;
        bool alive;
        try
        {
            isSystem = handle.IsSystemSounds;
            exePath = handle.ExecutablePath;
            key = AppKeys.For(isSystem, exePath, isSystem || exePath is not null ? null : handle.ProcessName);
            displayName = DisplayNames.Clean(handle.DisplayName) ?? "";
            volume = ClampVolume(handle.GetVolume());
            muted = handle.GetMute();
            alive = handle.IsProcessAlive();
        }
        catch (Exception e)
        {
            _log?.Invoke($"Skipping session that failed during setup: {e.Message}");
            _failedUntil[id] = _now + FailedSessionBackoffSeconds;
            DisposeQuietly(handle);
            return null;
        }

        if (!isSystem && IsKindtoolsSession(handle, exePath))
        {
            // Our own volume sound and Quick Pair's: feedback sounds at the volume the user just set, never leveled.
            _failedUntil[id] = _now + IgnoredSessionRecheckSeconds;
            DisposeQuietly(handle);
            return null;
        }

        TrackedApp? created = null;
        if (!_apps.TryGetValue(key, out var app))
        {
            var rule = _settings.RuleFor(key, displayName);
            double gain = _rememberedGain.TryGetValue(key, out double g) ? g : double.NaN;
            app = created = new TrackedApp(key, string.IsNullOrWhiteSpace(displayName) ? AppKeys.FileNameOf(key) : displayName,
                exePath, isSystem, new LevelingChannel(gain))
            {
                Rule = rule,
                Parameters = _settings.ParametersFor(rule),
            };
            _apps.Add(key, app);
        }

        var session = new TrackedSession(handle, id, app)
        {
            Volume = volume,
            Muted = muted,
            ProcessAlive = alive,
            // Treat the observed volume as "ours" so the next write brings it in line with the
            // app and a later difference is recognised as an external change.
            LastWritten = volume,
            LastFactor = 1,
        };
        if (created is null && app.ManualVolume > 0)
        {
            // A session joining a known app (e.g. a new stream). Its starting volume is whatever
            // Windows remembered for the app — possibly our own reduced value — so it simply
            // follows the app.
            session.LastFactor = (float)Math.Clamp(volume / app.ManualVolume, 0, 1);
        }
        app.Sessions.Add(session);
        _sessions.Add(id, session);
        return created;
    }

    /// <summary>Sets manual volume and per-session ratios once all of a new app's sessions are known.</summary>
    private void InitializeNewApp(TrackedApp app)
    {
        if (app.Sessions.Count == 0) return;
        float loudest = app.Sessions.Max(s => s.Volume);
        float manual = loudest;
        bool recovered = false;
        if (_journal.TryGet(_deviceId, app.Key, out float recorded))
        {
            if (loudest <= recorded + JournalResidueTolerance)
            {
                // A previous run did not get to restore this app: its current volume is our leftover.
                manual = recorded;
                recovered = true;
                _log?.Invoke($"Recovering manual volume {recorded:0.00} for {app.DisplayName} from the journal.");
            }
            else
            {
                // The user raised it in the meantime; their setting wins.
                _journal.Remove(_deviceId, app.Key);
                MarkJournalDirty();
            }
        }

        app.ManualVolume = manual;
        app.Applied = manual;
        foreach (var s in app.Sessions)
        {
            // Ratios from a crashed run are unknowable; recovered apps get the manual volume everywhere.
            s.Ratio = recovered || loudest <= 0 ? 1f : s.Volume / loudest;
            s.LastFactor = 1;
        }
        app.NeedsWrite = recovered;
    }

    private void ReadSessions(TrackedApp app)
    {
        foreach (var s in app.Sessions.ToList())
        {
            try
            {
                s.State = s.Handle.GetState();
                if (s.State == SessionState.Expired)
                {
                    RemoveSession(s);
                    continue;
                }
                s.Peak = s.Handle.GetPeak();
                s.Volume = s.Handle.GetVolume();
                s.Muted = s.Handle.GetMute();
            }
            catch (Exception e)
            {
                SessionFailed(s, e);
            }
        }
    }

    private void SessionFailed(TrackedSession s, Exception e)
    {
        _log?.Invoke($"Session of {s.App.DisplayName} became unusable: {e.Message}");
        _failedUntil[s.InstanceId] = _now + FailedSessionBackoffSeconds;
        RemoveSession(s);
        _refreshRequested = true;
    }

    private void RemoveSession(TrackedSession s)
    {
        if (!_sessions.Remove(s.InstanceId)) return;
        s.App.Sessions.Remove(s);
        DisposeQuietly(s.Handle);
    }

    private bool RemoveAppIfEmpty(TrackedApp app)
    {
        if (app.Sessions.Count > 0) return false;
        if (!_apps.Remove(app.Key)) return true;
        _rememberedGain[app.Key] = app.Channel.GainDb;
        // If the app vanished while we were holding it down, the journal entry stays so its next
        // appearance (this run or a later one) recovers the manual volume.
        if (!app.HoldsReducedVolume) RemoveJournalEntry(app);
        return true;
    }

    // ---------------------------------------------------------------- leveling

    private void DetectExternalChange(TrackedApp app)
    {
        foreach (var s in app.Sessions)
        {
            if (s.LastWritten is not float written || Math.Abs(s.Volume - written) <= ExternalChangeTolerance)
                continue;

            // Someone else (Windows mixer, the app's own volume control) moved the slider.
            float factor = s.LastFactor;
            if (app.Sessions.Count == 1 || app.ManualVolume <= 0 || factor <= 0.001f)
            {
                // One stream: that is simply the user's new volume for the app.
                float denominator = factor > 0.001f ? factor * Math.Max(s.Ratio, 0.001f) : 1f;
                app.ManualVolume = ClampVolume(s.Volume / denominator);
                if (factor <= 0.001f) s.Ratio = 1f;
            }
            else
            {
                // One of several streams changed: adjust that stream's share of the app volume.
                float ratio = s.Volume / (app.ManualVolume * factor);
                if (ratio > 1f)
                {
                    float grow = Math.Min(ratio, 1f / app.ManualVolume);
                    app.ManualVolume = ClampVolume(app.ManualVolume * grow);
                    foreach (var other in app.Sessions)
                        if (other != s) other.Ratio = Math.Clamp(other.Ratio / grow, 0f, 1f);
                    ratio = 1f;
                }
                s.Ratio = Math.Clamp(ratio, 0f, 1f);
            }
            s.LastWritten = s.Volume;
            app.NeedsWrite = true;
            _log?.Invoke($"External volume change for {app.DisplayName}: manual volume is now {app.ManualVolume:0.00}.");
            break;
        }
    }

    private void Level(TrackedApp app, double dt, double now)
    {
        bool leveling = _settings.LevelingEnabled && app.Rule.LevelingEnabled;
        bool active = app.Sessions.Exists(s => s.State == SessionState.Active);
        app.IsActive = active;

        double input = MaxInputPeak(app, out bool known);
        app.InputPeak = input;

        if (active)
        {
            app.InactiveSince = null;
            if (known) app.Channel.Process(input, dt, app.Parameters, adjustGain: leveling);
        }
        else
        {
            app.InactiveSince ??= now;
        }

        bool restoreBecauseIdle = !active && now - app.InactiveSince >= InactiveRestoreDelaySeconds;
        if (leveling && !restoreBecauseIdle)
        {
            // Leveling resumed in the middle of a return: continue from the current volume, no jump.
            if (app.ReturnStepDb is not null && app.Factor < 1 && !double.IsNaN(app.Channel.GainDb))
                app.Channel.SetGain(Decibels.FromLinear(app.Factor) + app.Parameters.MaxBoostDb, app.Parameters);
            app.ReturnStepDb = null;
            app.Factor = LevelingChannel.VolumeFactor(app.Channel.GainDb, app.Parameters);
        }
        else
        {
            AdvanceReturn(app, dt);
        }
        app.Applied = app.ManualVolume * (float)app.Factor;
        app.IsLeveling = leveling;
    }

    /// <summary>Moves the app's factor up to 1 linearly in dB so the whole return takes about <see cref="ReturnSeconds"/>.</summary>
    private static void AdvanceReturn(TrackedApp app, double dt)
    {
        if (app.Factor >= 1 - 1e-6)
        {
            app.Factor = 1;
            app.ReturnStepDb = null;
            return;
        }
        double db = Math.Max(Decibels.FromLinear(app.Factor), -60);
        app.ReturnStepDb ??= -db / ReturnSeconds; // dB per second, fixed at the start of the return
        db += app.ReturnStepDb.Value * dt;
        if (db >= -0.01)
        {
            app.Factor = 1;
            app.ReturnStepDb = null;
        }
        else
        {
            app.Factor = Decibels.ToLinear(db);
        }
    }

    private double MaxInputPeak(TrackedApp app, out bool known)
    {
        double input = 0;
        known = false;
        foreach (var s in app.Sessions)
        {
            double peak = s.Peak;
            if (!double.IsFinite(peak) || peak < 0) peak = 0;
            if (_source.MeterIncludesSessionVolume)
            {
                // The meter shows the level after the session volume; undo that to get the app's
                // own level. When muted or at zero it is unknowable, so the session is skipped.
                if (s.Muted || s.Volume < 0.001f) continue;
                peak /= s.Volume;
            }
            input = Math.Max(input, peak);
            known = true;
        }
        return input;
    }

    private void WriteVolumes(TrackedApp app)
    {
        bool reduced = app.Applied < app.ManualVolume - Epsilon;
        float factor = reduced ? (float)app.Factor : 1f;

        if (reduced) RecordInJournal(app);

        foreach (var s in app.Sessions.ToList())
        {
            float target = ClampVolume(app.ManualVolume * factor * s.Ratio);
            // Inaudible steps are skipped, but reaching the manual volume itself is always
            // written, otherwise a slow release would stop just short of it.
            if (!app.NeedsWrite && s.LastWritten is float last &&
                (reduced ? !VolumeDiffers(last, target) : Math.Abs(last - target) <= 1e-6f))
                continue;
            try
            {
                s.Handle.SetVolume(target);
                s.LastWritten = target;
                s.Volume = target;
                s.LastFactor = factor;
            }
            catch (Exception e)
            {
                SessionFailed(s, e);
            }
        }
        app.NeedsWrite = false;

        if (!reduced) RemoveJournalEntry(app);
    }

    /// <summary>
    /// Records the manual volume BEFORE the app is held below it, so a crash cannot lose it. A new
    /// entry or a raised value is saved immediately (recovering a too-low value would be wrong);
    /// a lowered value is saved shortly after.
    /// </summary>
    private void RecordInJournal(TrackedApp app)
    {
        bool had = _journal.TryGet(_deviceId, app.Key, out float old);
        if (had && Math.Abs(old - app.ManualVolume) <= 1e-6f) return;
        _journal.Set(_deviceId, app.Key, app.ManualVolume);
        if (!had || app.ManualVolume > old)
        {
            if (!_journal.Save() && _now - _lastJournalError > 60)
            {
                _lastJournalError = _now;
                _log?.Invoke("Warning: the volume journal could not be saved; crash recovery may be incomplete.");
            }
            _journalDirtySince = null;
        }
        else
        {
            MarkJournalDirty();
        }
    }

    private void RestoreApp(TrackedApp app)
    {
        bool allRestored = true;
        float manual = app.ManualVolume;
        if (app.Rule.Excluded && _journal.TryGet(_deviceId, app.Key, out float recorded)) manual = recorded;
        foreach (var s in app.Sessions.ToList())
        {
            float target = ClampVolume(manual * s.Ratio);
            if (s.LastWritten is float last && Math.Abs(last - target) <= 1e-6f && Math.Abs(s.Volume - target) <= ExternalChangeTolerance)
                continue;
            try
            {
                s.Handle.SetVolume(target);
                s.LastWritten = target;
                s.Volume = target;
                s.LastFactor = 1;
            }
            catch (Exception e)
            {
                allRestored = false;
                _log?.Invoke($"Could not restore {app.DisplayName}: {e.Message}");
            }
        }
        app.Applied = manual;
        app.Factor = 1;
        if (allRestored) RemoveJournalEntry(app);
    }

    private static bool VolumeDiffers(float a, float b)
    {
        float diff = Math.Abs(a - b);
        if (diff <= Epsilon) return false;
        if (a <= 0 || b <= 0) return true;
        return Math.Abs(Decibels.FromLinear(a / b)) > 0.05; // inaudible steps are skipped
    }

    // ---------------------------------------------------------------- journal

    private void RemoveJournalEntry(TrackedApp app)
    {
        if (!_journal.TryGet(_deviceId, app.Key, out _)) return;
        _journal.Remove(_deviceId, app.Key);
        MarkJournalDirty();
    }

    private void MarkJournalDirty()
    {
        if (_journal.IsDirty) _journalDirtySince ??= _now;
    }

    private void SaveJournalIfDue(double now)
    {
        if (!_journal.IsDirty)
        {
            _journalDirtySince = null;
            return;
        }
        _journalDirtySince ??= now;
        if (now - _journalDirtySince >= JournalSaveDelaySeconds)
        {
            _journal.Save();
            _journalDirtySince = null;
        }
    }

    // ---------------------------------------------------------------- snapshot

    private MixerSnapshot BuildSnapshot()
    {
        var apps = new List<AppSnapshot>(_apps.Count);
        foreach (var app in _apps.Values)
        {
            if (!app.IsVisible) continue;
            bool muted = app.Sessions.TrueForAll(s => s.Muted);
            double output = muted ? 0 : app.InputPeak * app.Applied;
            apps.Add(new AppSnapshot(
                Key: app.Key,
                DisplayName: app.DisplayName,
                ExecutablePath: app.ExecutablePath,
                IsSystemSounds: app.IsSystemSounds,
                SessionCount: app.Sessions.Count,
                IsActive: app.IsActive,
                ManualVolume: app.ManualVolume,
                AppliedVolume: app.Applied,
                Muted: muted,
                InputPeakDb: Decibels.FromLinear(app.InputPeak),
                OutputPeakDb: Decibels.FromLinear(output),
                LoudnessDb: app.Channel.LoudnessDb,
                GainReductionDb: Decibels.FromLinear(app.Factor),
                IsLeveling: app.IsLeveling && !app.Rule.Excluded,
                IsGated: app.Channel.IsGated,
                Rule: app.Rule));
        }
        apps.Sort(static (a, b) =>
        {
            if (a.IsSystemSounds != b.IsSystemSounds) return a.IsSystemSounds ? 1 : -1;
            int c = string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase);
            return c != 0 ? c : string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase);
        });
        bool returning = _apps.Values.Any(a => a.ReturnStepDb is not null || a.PendingExclusion);
        return new MixerSnapshot(_deviceId, _settings.LevelingEnabled, apps, returning);
    }

    // ---------------------------------------------------------------- helpers

    private static float ClampVolume(float v) => float.IsFinite(v) ? Math.Clamp(v, 0f, 1f) : 1f;

    private void DisposeQuietly(IAudioSession handle)
    {
        try { handle.Dispose(); }
        catch (Exception e) { _log?.Invoke($"Releasing a session failed: {e.Message}"); }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private sealed class TrackedSession(IAudioSession handle, string instanceId, TrackedApp app)
    {
        public IAudioSession Handle { get; } = handle;
        public string InstanceId { get; } = instanceId;
        public TrackedApp App { get; } = app;
        public SessionState State { get; set; } = SessionState.Inactive;
        public float Peak { get; set; }
        public float Volume { get; set; }
        public bool Muted { get; set; }
        public bool ProcessAlive { get; set; } = true;

        /// <summary>This session's share of the app's manual volume (0..1).</summary>
        public float Ratio { get; set; } = 1f;

        public float? LastWritten { get; set; }

        /// <summary>Leveling factor in effect when <see cref="LastWritten"/> was written.</summary>
        public float LastFactor { get; set; } = 1f;
    }

    private sealed class TrackedApp(string key, string displayName, string? exePath, bool isSystem, LevelingChannel channel)
    {
        public string Key { get; } = key;
        public string DisplayName { get; } = displayName;
        public string? ExecutablePath { get; } = exePath;
        public bool IsSystemSounds { get; } = isSystem;
        public LevelingChannel Channel { get; } = channel;
        public List<TrackedSession> Sessions { get; } = [];
        public required AppRule Rule { get; set; }
        public required LevelerParameters Parameters { get; set; }
        public float ManualVolume { get; set; } = 1f;
        public float Applied { get; set; } = 1f;
        public double Factor { get; set; } = 1;
        public double InputPeak { get; set; }
        public bool IsActive { get; set; }
        public bool IsLeveling { get; set; }
        public bool NeedsWrite { get; set; }

        /// <summary>dB per second of a gentle return in progress; null when not returning.</summary>
        public double? ReturnStepDb { get; set; }

        /// <summary>Excluded, but still returning gently to the manual volume before it is left alone.</summary>
        public bool PendingExclusion { get; set; }
        public double? InactiveSince { get; set; }
        public double NextRestoreAttempt { get; set; } = double.NegativeInfinity;

        public bool HoldsReducedVolume =>
            Sessions.Count == 0
                ? Applied < ManualVolume - Epsilon
                : Sessions.Exists(s => s.LastWritten < ManualVolume * s.Ratio - Epsilon);

        /// <summary>Hidden: every session belongs to an exited process and nothing is playing.</summary>
        public bool IsVisible => IsSystemSounds || IsActive || Sessions.Exists(s => s.ProcessAlive);
    }
}
