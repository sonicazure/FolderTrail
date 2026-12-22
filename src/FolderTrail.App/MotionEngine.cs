using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Threading;

namespace FolderTrail;

/// <summary>
/// Unified VSync-driven analytic motion scheduler backed by Stopwatch high-resolution time.
/// Automatically subscribes to CompositionTarget.Rendering only while active animations exist (0% idle overhead)
/// and runs at the monitor's native refresh rate (60–240+ Hz) with frame-rate-independent analytic physics.
/// </summary>
internal static class MotionEngine
{
    private static readonly double InvFreq = 1.0 / Stopwatch.Frequency;
    private static readonly List<Track> Active = new(16);
    private static readonly List<Track> PendingAdd = new(8);
    private static bool _hooked;
    private static bool _iterating;
    private static long _lastTimestamp;
    private static DispatcherTimer? _watchdog;

    internal static double NowSeconds => Stopwatch.GetTimestamp() * InvFreq;
    internal static double NowMilliseconds => Stopwatch.GetTimestamp() * (1000.0 / Stopwatch.Frequency);

    internal static double EaseOutQuint(double t)
    {
        double inv = 1.0 - Math.Clamp(t, 0.0, 1.0);
        double inv2 = inv * inv;
        return 1.0 - inv2 * inv2 * inv;
    }

    internal static double EaseOutCubic(double t)
    {
        double inv = 1.0 - Math.Clamp(t, 0.0, 1.0);
        return 1.0 - inv * inv * inv;
    }

    internal static double EaseOutExpo(double t)
    {
        double u = Math.Clamp(t, 0.0, 1.0);
        return u >= 1.0 ? 1.0 : 1.0 - Math.Pow(2.0, -10.0 * u);
    }

    /// <summary>
    /// Exact frame-rate-independent exponential decay: moves <paramref name="current"/> toward <paramref name="target"/>
    /// with time constant 1/<paramref name="lambda"/> seconds. Mathematically identical at 60Hz, 120Hz, 144Hz, and 240Hz.
    /// </summary>
    internal static double Damp(double current, double target, double lambda, double dtSeconds)
        => target + (current - target) * Math.Exp(-lambda * dtSeconds);

    internal static Track RunTimed(
        object owner,
        string key,
        double durationMilliseconds,
        Action<double> onProgress,
        Action? onCompleted = null)
    {
        Cancel(owner, key);
        double durationSec = Math.Max(0.001, durationMilliseconds / 1000.0);
        var track = new TimedTrack(owner, key, NowSeconds, durationSec, onProgress, onCompleted);
        AddTrack(track);
        // Apply t=0 immediately so the very first frame never flashes the settled state.
        onProgress(0.0);
        return track;
    }

    internal static Track RunContinuous(
        object owner,
        string key,
        Func<double, bool> onStep,
        Action? onCompleted = null)
    {
        Cancel(owner, key);
        var track = new ContinuousTrack(owner, key, onStep, onCompleted);
        AddTrack(track);
        return track;
    }

    internal static void Cancel(object owner, string key)
    {
        for (int i = 0; i < Active.Count; i++)
        {
            if (ReferenceEquals(Active[i].Owner, owner) && Active[i].Key == key)
                Active[i].Cancelled = true;
        }
        for (int i = 0; i < PendingAdd.Count; i++)
        {
            if (ReferenceEquals(PendingAdd[i].Owner, owner) && PendingAdd[i].Key == key)
                PendingAdd[i].Cancelled = true;
        }
    }

    internal static void CancelAll(object owner)
    {
        for (int i = 0; i < Active.Count; i++)
        {
            if (ReferenceEquals(Active[i].Owner, owner))
                Active[i].Cancelled = true;
        }
        for (int i = 0; i < PendingAdd.Count; i++)
        {
            if (ReferenceEquals(PendingAdd[i].Owner, owner))
                PendingAdd[i].Cancelled = true;
        }
    }

    private static void AddTrack(Track track)
    {
        if (_iterating) PendingAdd.Add(track);
        else Active.Add(track);
        EnsureHooked();
    }

    private static void EnsureHooked()
    {
        if (_hooked) return;
        _hooked = true;
        _lastTimestamp = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnRendering;
        _watchdog ??= CreateWatchdog();
        if (!_watchdog.IsEnabled) _watchdog.Start();
    }

    private static DispatcherTimer CreateWatchdog()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) =>
        {
            if (!_hooked || _iterating) return;
            // Only intervene if DWM throttled CompositionTarget.Rendering (e.g. occluded window on battery).
            double elapsedMs = (Stopwatch.GetTimestamp() - _lastTimestamp) * (1000.0 / Stopwatch.Frequency);
            if (elapsedMs >= 20.0) StepAll();
        };
        return timer;
    }

    private static void UnhookIfIdle()
    {
        if (!_hooked || Active.Count > 0 || PendingAdd.Count > 0) return;
        _hooked = false;
        CompositionTarget.Rendering -= OnRendering;
        _watchdog?.Stop();
    }

    internal static void FlushExpired()
    {
        if (!_hooked || _iterating) return;
        StepAll();
    }

    private static void OnRendering(object? sender, EventArgs e) => StepAll();

    private static void StepAll()
    {
        if (_iterating) return;
        long nowTs = Stopwatch.GetTimestamp();
        double dtSec = Math.Clamp((nowTs - _lastTimestamp) * InvFreq, 0.0005, 0.05);
        _lastTimestamp = nowTs;
        double nowSec = nowTs * InvFreq;

        _iterating = true;
        try
        {
            for (int i = 0; i < Active.Count; i++)
            {
                var track = Active[i];
                if (track.Cancelled) continue;
                try
                {
                    if (!track.Step(nowSec, dtSec))
                    {
                        track.Finished = true;
                        if (!track.Cancelled) track.OnCompleted?.Invoke();
                    }
                }
                catch (Exception ex)
                {
                    Paths.Log($"MotionEngine[{track.Key}] error: {ex}");
                    track.Finished = true;
                }
            }
        }
        finally
        {
            _iterating = false;
        }

        // Compact finished / cancelled tracks in-place without allocating.
        int write = 0;
        for (int read = 0; read < Active.Count; read++)
        {
            var t = Active[read];
            if (!t.Cancelled && !t.Finished)
                Active[write++] = t;
        }
        if (write < Active.Count)
            Active.RemoveRange(write, Active.Count - write);

        if (PendingAdd.Count > 0)
        {
            for (int i = 0; i < PendingAdd.Count; i++)
            {
                if (!PendingAdd[i].Cancelled) Active.Add(PendingAdd[i]);
            }
            PendingAdd.Clear();
        }

        UnhookIfIdle();
    }

    internal abstract class Track(object owner, string key, Action? onCompleted)
    {
        internal object Owner { get; } = owner;
        internal string Key { get; } = key;
        internal Action? OnCompleted { get; } = onCompleted;
        internal bool Cancelled;
        internal bool Finished;
        internal abstract bool Step(double nowSec, double dtSec);
    }

    private sealed class TimedTrack(
        object owner,
        string key,
        double startSec,
        double durationSec,
        Action<double> onProgress,
        Action? onCompleted) : Track(owner, key, onCompleted)
    {
        internal override bool Step(double nowSec, double dtSec)
        {
            double raw = (nowSec - startSec) / durationSec;
            if (raw >= 1.0)
            {
                onProgress(1.0);
                return false;
            }
            onProgress(Math.Max(0.0, raw));
            return true;
        }
    }

    private sealed class ContinuousTrack(
        object owner,
        string key,
        Func<double, bool> onStep,
        Action? onCompleted) : Track(owner, key, onCompleted)
    {
        internal override bool Step(double nowSec, double dtSec) => onStep(dtSec);
    }
}
