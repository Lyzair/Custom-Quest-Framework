using RimWorld;
using UnityEngine;
using Verse;

namespace QuestEditor_Library;

public sealed class GameComponent_Cinematics : GameComponent, ISignalReceiver
{
    public GameComponent_Cinematics(Game game) { this.game = game; }

    public static GameComponent_Cinematics? Instance => Current.Game?.GetComponent<GameComponent_Cinematics>();

    /// <summary>
    /// Optional hook, set by a multiplayer integration: returns true while every peer runs the same simulation
    /// (a multiplayer session). Playback is then lockstep: cinematics start, advance, time out and finish only
    /// from <see cref="GameComponentTick"/>, with every wait measured in game ticks (a real-time step counts
    /// 60 ticks per second); the view (screen, camera, current map) is attached per peer from
    /// <see cref="GameComponentUpdate"/> and never feeds back into playback; a skip goes through
    /// <see cref="RequestStop"/>, which the integration syncs. Previews, editor control and dialog steps
    /// (their window closes per peer) are refused. Null or false: single player, unchanged frame-driven playback.
    /// </summary>
    public static Func<bool>? LockstepPlayback;

    public static bool Lockstep => LockstepPlayback?.Invoke() == true;

    /// <summary>
    /// Stop the active cinematic with <paramref name="outcome"/> if it still is the one numbered
    /// <paramref name="playId"/>. The entry point for player requests (skip button, cancel key): a
    /// multiplayer integration syncs this method, so the request reaches every peer as one command.
    /// </summary>
    public static void RequestStop(int playId, CQFCinematicOutcome outcome)
    {
        GameComponent_Cinematics? host = Instance;
        CQFCinematicInstance? current = host?.active;
        if (host == null || current == null || current.PlayId != playId) return;
        host.Stop(current, outcome);
    }

    /// <summary>The view is attached to <paramref name="instance"/> on this peer.</summary>
    public bool ShowsPresentation(CQFCinematicInstance instance) => screen != null && ReferenceEquals(screen.Instance, instance);
    public CQFCinematicInstance? Active => active;
    public IReadOnlyList<CQFCinematicInstance> Queue => queue;

    public CQFCinematicInstance Play(CQFCinematicDef definition, Dictionary<string, TargetInfo> targets, Quest? quest = null, bool preview = false)
    {
        if (disposed || !ReferenceEquals(game, Current.Game)) throw new InvalidOperationException("[CQF] Cinematic host is not current.");
        if (definition == null) throw new ArgumentNullException(nameof(definition));
        string[] errors = definition.ConfigErrors().ToArray();
        if (errors.Length > 0) throw new InvalidDataException("[CQF] Invalid cinematic " + definition.defName + ":\n" + string.Join("\n", errors));
        if (queue.Count >= 64) throw new InvalidOperationException("[CQF] Cinematic queue is full.");
        if (Lockstep)
        {
            if (preview) throw new InvalidOperationException("[CQF] Cinematic previews are not available in a multiplayer game.");
            if (ContainsDialog(definition.steps))
                throw new InvalidOperationException("[CQF] Cinematic " + definition.defName + " has a dialog step, which cannot play in a multiplayer game.");
        }
        CQFCinematicInstance instance = new(definition, targets, quest, preview, unchecked(++lastPlayId));
        queue.Add(instance);
        EnsureLifetime();
        return instance;
    }

    public void Stop(CQFCinematicInstance instance, CQFCinematicOutcome outcome = CQFCinematicOutcome.Cancelled)
    {
        if (outcome is CQFCinematicOutcome.Pending or CQFCinematicOutcome.Playing) throw new ArgumentOutOfRangeException(nameof(outcome));
        if (outcome == CQFCinematicOutcome.Skipped && !instance.AllowSkip && !instance.IsPreview) return;
        if (!ReferenceEquals(instance, active) && !queue.Contains(instance)) return;
        bool current = ReferenceEquals(game, Current.Game) && Current.ProgramState == ProgramState.Playing;
        try { instance.Finish(outcome, current); }
        catch (Exception error)
        {
            instance.MarkFailed();
            Log.Error("[CQF] Cinematic termination failed: " + instance.Definition?.defName + "\n" + error);
        }
        finally
        {
            queue.Remove(instance);
            CQFPresentationGate.For(game).Release(instance);
            if (ReferenceEquals(active, instance))
            {
                active = null;
                CQFCinematicScreen? closing = screen;
                screen = null;
                closing?.Release();
            }
        }
        if (current)
        {
            try { instance.NotifyFinished(); }
            catch (Exception error) { Log.Error("[CQF] Cinematic result signal failed: " + error); }
        }
    }

    public void RegisterEditorControl(CQFCinematicInstance instance, bool paused = false)
    {
        if (Lockstep) throw new InvalidOperationException("[CQF] Cinematic editor control is not available in a multiplayer game.");
        if (disposed || !ReferenceEquals(game, Current.Game) || (!ReferenceEquals(active, instance) && !queue.Contains(instance)))
            throw new InvalidOperationException("[CQF] Cinematic editor control requires an instance owned by the current host.");
        instance.SetEditorControlled(true);
        instance.SetPreviewPaused(paused);
    }

    public void SetPreviewPaused(CQFCinematicInstance instance, bool paused)
    {
        ValidateManualControl(instance);
        instance.SetPreviewPaused(paused);
        if (screen != null) screen.forcePause = instance.PauseGame || paused;
        lastUpdate = Time.realtimeSinceStartup;
    }

    public void StepPreview(CQFCinematicInstance instance, float seconds = 1f / 60f)
    {
        ValidateManualControl(instance);
        if (float.IsNaN(seconds) || float.IsInfinity(seconds) || seconds < 0f || seconds > 1f)
            throw new ArgumentOutOfRangeException(nameof(seconds));
        SetPreviewPaused(instance, true);
        int ticks = instance.ConsumeControlTicks(seconds);
        if (!instance.IsPreview)
            for (int tick = 0; tick < ticks && ReferenceEquals(active, instance); tick++) Find.TickManager.DoSingleTick();
        if (ReferenceEquals(active, instance)) AdvanceActive(seconds, ticks);
    }

    public override void StartedNewGame() => Find.SignalManager.RegisterReceiver(this);

    public override void LoadedGame()
    {
        Find.SignalManager.RegisterReceiver(this);
        if (active != null) { queue.Insert(0, active); active = null; }
        lastUpdate = -1f;
        if (queue.Count > 0) EnsureLifetime();
    }

    public override void GameComponentTick()
    {
        if (disposed || Scribe.mode != LoadSaveMode.Inactive) return;
        if (Lockstep)
        {
            TickLockstep();
            return;
        }
        if (active == null || active.PreviewPaused || active.IsPreview) return;
        AdvanceActive(0f, 1);
    }

    // Same order on every peer: start the queue head (simulation part only), then advance one tick. A joining
    // client's LoadedGame moved its active cinematic back to the queue head; restarting it here restores the
    // step bindings and lands on the state the host's still-active instance has after the same tick.
    private void TickLockstep()
    {
        if (active == null)
        {
            if (queue.Count == 0) return;
            CQFCinematicInstance candidate = queue[0];
            queue.RemoveAt(0);
            active = candidate;
            try { candidate.StartSimulation(); }
            catch (Exception error)
            {
                Log.Error("[CQF] Cinematic start failed: " + candidate.Definition?.defName + "\n" + error);
                Stop(candidate, CQFCinematicOutcome.Failed);
                return;
            }
        }
        AdvanceActive(1f / 60f, 1);
    }

    // Per peer and frame: show the active cinematic. Nothing here changes playback.
    private void UpdatePresentation()
    {
        if (LongEventHandler.ShouldWaitForEvent) return;
        CQFCinematicInstance? current = active;
        if (screen != null && !ReferenceEquals(screen.Instance, current)) DetachPresentation(screen.Instance);
        if (current == null || current.Outcome != CQFCinematicOutcome.Playing || screen != null || ReferenceEquals(dismissed, current)) return;
        if (!game.PlayerHasControl || !CQFPresentationGate.For(game).TryAcquire(current)) return;
        try
        {
            current.AttachPresentation();
            screen = new CQFCinematicScreen(this, current);
            screen.forcePause = current.PauseGame;
            Find.WindowStack.Add(screen);
            EnsureLifetime();
        }
        catch (Exception error)
        {
            Log.Error("[CQF] Cinematic presentation failed: " + current.Definition?.defName + "\n" + error);
            DetachPresentation(current);
        }
    }

    /// <summary>
    /// Lockstep only: drop this peer's view of <paramref name="instance"/> (its screen closed, or drawing it
    /// failed) without touching playback. It is not shown again on this peer.
    /// </summary>
    public void DetachPresentation(CQFCinematicInstance instance)
    {
        dismissed = instance;
        CQFPresentationGate.For(game).Release(instance);
        if (screen != null && ReferenceEquals(screen.Instance, instance))
        {
            CQFCinematicScreen closing = screen;
            screen = null;
            closing.Release();
        }
    }

    private static bool ContainsDialog(IEnumerable<CQFCinematicStep>? steps)
        => steps != null && steps.Any(step => step is CQFCinematicStep_Dialog
            || step is CQFCinematicStep_Sequence sequence && ContainsDialog(sequence.steps)
            || step is CQFCinematicStep_Parallel parallel && ContainsDialog(parallel.steps));

    public override void GameComponentUpdate()
    {
        if (disposed || Scribe.mode != LoadSaveMode.Inactive) return;
        if (Lockstep)
        {
            UpdatePresentation();
            return;
        }
        float now = Time.realtimeSinceStartup;
        float delta = lastUpdate < 0f ? 0f : Mathf.Max(0f, now - lastUpdate);
        lastUpdate = now;
        if (LongEventHandler.ShouldWaitForEvent) return;
        if (active == null)
        {
            if (queue.Count == 0 || !game.PlayerHasControl) return;
            CQFCinematicInstance candidate = queue[0];
            if (!CQFPresentationGate.For(game).TryAcquire(candidate)) return;
            queue.RemoveAt(0);
            active = candidate;
            try
            {
                active.Start();
                screen = new CQFCinematicScreen(this, active);
                screen.forcePause = active.PauseGame || active.PreviewPaused;
                Find.WindowStack.Add(screen);
                EnsureLifetime();
            }
            catch (Exception error)
            {
                Log.Error("[CQF] Cinematic start failed: " + candidate.Definition?.defName + "\n" + error);
                Stop(candidate, CQFCinematicOutcome.Failed);
                return;
            }
            delta = 0f;
        }
        if (!active.PreviewPaused) AdvanceActive(delta, active.IsPreview ? active.ConsumeControlTicks(delta) : 0);
    }

    public void Notify_SignalReceived(Signal signal)
    {
        CQFCinematicInstance? current = active;
        if (current == null) return;
        Dictionary<string, int> signals = current.SignalVersions;
        if (signals.TryGetValue(signal.tag, out int previous)) signals[signal.tag] = unchecked(previous + 1);
    }

    public override void ExposeData()
    {
        CQFCinematicInstance? savedActive = active?.IsPreview == true ? null : active;
        List<CQFCinematicInstance> savedQueue = Scribe.mode == LoadSaveMode.Saving ? queue.Where(instance => !instance.IsPreview).ToList() : queue;
        Scribe_Deep.Look(ref savedActive, "CQF_cinematic");
        Scribe_Collections.Look(ref savedQueue, "CQF_cinematicQueue", LookMode.Deep);
        Scribe_Values.Look(ref lastPlayId, "CQF_cinematicLastPlayId");
        if (Scribe.mode != LoadSaveMode.Saving)
        {
            active = savedActive;
            queue = savedQueue ?? new();
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (CQFCinematicInstance instance in queue.ToArray()) Stop(instance);
        if (active != null) Stop(active);
        lifetime?.Release();
        lifetime = null;
    }

    private void AdvanceActive(float delta, int ticks)
    {
        if (active == null) return;
        CQFCinematicInstance current = active;
        try
        {
            // Single player cancels when the player looks away from the cinematic's map; in lockstep the view is
            // per peer and must not decide playback.
            if (current.Map == null || current.Map.Disposed || (!Lockstep && Find.CurrentMap != current.Map))
            {
                Stop(current, CQFCinematicOutcome.Cancelled);
                return;
            }
            if (current.Advance(delta, ticks) && ReferenceEquals(active, current)) Stop(current, CQFCinematicOutcome.Completed);
        }
        catch (Exception error)
        {
            Log.Error("[CQF] Cinematic playback failed: " + current.Definition?.defName + ", step=" + current.StepIndex + "\n" + error);
            Stop(current, CQFCinematicOutcome.Failed);
        }
    }

    private void ValidateManualControl(CQFCinematicInstance instance)
    {
        if (Lockstep) throw new InvalidOperationException("[CQF] Manual cinematic control is not available in a multiplayer game.");
        if (disposed || !ReferenceEquals(game, Current.Game) || !ReferenceEquals(active, instance)
            || (!instance.IsPreview && !instance.IsEditorControlled) || instance.Outcome != CQFCinematicOutcome.Playing)
            throw new InvalidOperationException("[CQF] Manual cinematic control requires an active preview or registered editor test.");
    }

    private void EnsureLifetime()
    {
        if (lifetime != null) return;
        GameObject owner = new("CQF_CinematicLifetime");
        UnityEngine.Object.DontDestroyOnLoad(owner);
        lifetime = owner.AddComponent<CQFCinematicLifetime>();
        lifetime.Initialize(this, game);
    }

    private readonly Game game;
    private List<CQFCinematicInstance> queue = new();
    private CQFCinematicInstance? active;
    private CQFCinematicScreen? screen;
    private CQFCinematicLifetime? lifetime;
    private float lastUpdate = -1f;
    private bool disposed;
    private int lastPlayId;
    private CQFCinematicInstance? dismissed;
}
