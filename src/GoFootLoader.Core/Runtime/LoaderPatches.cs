using Godot;
using HarmonyLib;
using GoFootLoader.UI;

namespace GoFootLoader.Runtime;

internal static class LoaderPatches
{
    /// <summary>
    /// Classes de patch aplicadas uma a uma (cada uma com seu próprio try/catch) para que um método
    /// renomeado num update do jogo não impeça os demais patches. Ordem = prioridade.
    /// </summary>
    internal static readonly Type[] PatchClasses =
    {
        typeof(GameManagerReadyPatch),
        typeof(MainMenuReadyPatch),
        typeof(MatchPreparePatch),
        typeof(MatchForMatchPatch),
        typeof(MatchStartPatch),
        typeof(MatchTickPatch),
        typeof(MatchDayExitTreePatch)
    };

    internal static Type GameManagerReadyPatchType => typeof(GameManagerReadyPatch);
    internal static Type MainMenuReadyPatchType => typeof(MainMenuReadyPatch);

    [HarmonyPatch(typeof(GameManager), nameof(GameManager._Ready))]
    private static class GameManagerReadyPatch
    {
        private static void Postfix(GameManager __instance)
        {
            LoaderLogger.Info("GameManager._Ready detectado; agendando OnGameReady dos mods.");
            Callable.From(() => CoreBootstrap.OnGameManagerReady(__instance)).CallDeferred();
        }
    }

    [HarmonyPatch(typeof(MainMenu), nameof(MainMenu._Ready))]
    private static class MainMenuReadyPatch
    {
        private static void Postfix(MainMenu __instance)
        {
            OnlineGuard.SetActiveMatch(null);

            if (!CoreBootstrap.Config.ShowMainMenuButton)
            {
                return;
            }

            Callable.From(() => MainMenuModsButton.AttachTo(__instance)).CallDeferred();
        }
    }

    [HarmonyPatch(typeof(MatchSimulationController), nameof(MatchSimulationController.Prepare))]
    private static class MatchPreparePatch
    {
        private static void Postfix(MatchSimulationController __result)
        {
            OnlineGuard.SetActiveMatch(__result);
        }
    }

    [HarmonyPatch(typeof(MatchSimulationController), nameof(MatchSimulationController.ForMatch))]
    private static class MatchForMatchPatch
    {
        private static void Postfix(MatchSimulationController __result)
        {
            OnlineGuard.SetActiveMatch(__result);
        }
    }

    [HarmonyPatch(typeof(MatchSimulationController), nameof(MatchSimulationController.Start))]
    private static class MatchStartPatch
    {
        private static void Postfix(MatchSimulationController __instance)
        {
            OnlineGuard.MarkStarted(__instance);
        }
    }

    [HarmonyPatch(typeof(MatchSimulationController), nameof(MatchSimulationController.Tick))]
    private static class MatchTickPatch
    {
        private static void Postfix(MatchSimulationController __instance)
        {
            if (__instance != null)
            {
                OnlineGuard.SetActiveMatch(__instance);
            }
        }
    }

    [HarmonyPatch(typeof(MatchDay), nameof(MatchDay._ExitTree))]
    private static class MatchDayExitTreePatch
    {
        private static void Postfix()
        {
            OnlineGuard.SetActiveMatch(null);
        }
    }
}
