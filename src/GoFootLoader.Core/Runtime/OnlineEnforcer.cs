using Godot;
using GoFootLoader.Api;

namespace GoFootLoader.Runtime;

/// <summary>
/// Monitora (na thread principal, a cada <see cref="PollIntervalMs"/>) se a sessão é online/remota e,
/// nas transições, suspende/reativa os mods com allowOnline=false via <see cref="ModHost.ApplySessionMode"/>.
/// Falha fechada: qualquer erro na verificação conta como online (ver <see cref="OnlineGuard.IsOnlineOrRemote"/>).
/// </summary>
internal static class OnlineEnforcer
{
    private const ulong PollIntervalMs = 250;

    private static int _started;
    private static ulong _nextPollAt;
    private static bool _lastOnline;

    public static void Start(GameManager gameManager)
    {
        SceneTree? tree = gameManager.GetTree();
        if (tree == null)
        {
            LoaderLogger.Error("OnlineEnforcer: SceneTree indisponível; mods offline NÃO serão suspensos em sessões online.");
            return;
        }

        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            return;
        }

        tree.ProcessFrame += OnProcessFrame;
        LoaderLogger.Info($"OnlineEnforcer ativo (verificação a cada {PollIntervalMs} ms).");

        // Avaliação imediata cobre hot-attach com sessão online já aberta.
        Evaluate(initial: true);
    }

    private static void OnProcessFrame()
    {
        ulong now = Time.GetTicksMsec();
        if (now < _nextPollAt)
        {
            return;
        }
        _nextPollAt = now + PollIntervalMs;
        Evaluate(initial: false);
    }

    private static void Evaluate(bool initial)
    {
        bool online = OnlineGuard.IsOnlineOrRemote();

        if (!initial && online == _lastOnline)
        {
            if (online)
            {
                ModHost.EnforceSuspension();
            }
            return;
        }

        bool wasOnline = _lastOnline;
        _lastOnline = online;

        if (!online && !wasOnline)
        {
            // Avaliação inicial em sessão offline: nada a fazer.
            return;
        }

        try
        {
            int changed = ModHost.ApplySessionMode(online);
            LoaderLogger.Info(
                $"Sessão mudou: {(wasOnline ? "online" : "offline")} -> {(online ? "online/remota" : "offline")}; " +
                $"{changed} mod(s) {(online ? "suspenso(s)" : "reativado(s)")}.");

            if (changed > 0)
            {
                ModContextImpl.DispatchToast(
                    online
                        ? $"Sessão online: {changed} mod(s) offline suspenso(s)."
                        : $"Sessão offline: {changed} mod(s) reativado(s).",
                    online ? ToastKind.Warning : ToastKind.Success);
            }
        }
        catch (Exception ex)
        {
            LoaderLogger.Error("OnlineEnforcer: erro ao aplicar modo de sessão", ex);
        }
    }
}
