using Godot;
using HarmonyLib;
using SysDict = System.Collections.Generic.Dictionary<string, Godot.Variant>;

namespace GoFootLoader.Runtime;

internal static class OnlineGuard
{
    private static readonly AccessTools.FieldRef<SaveManager, string>? SavePathRef =
        TryCreateFieldRef<SaveManager, string>("_currentSavePath");

    private static readonly object Marker = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MatchSimulationController, object> CompletedMatches = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MatchSimulationController, object> CompletionSubscribed = new();

    private static WeakReference<MatchSimulationController>? _activeMatchRef;
    private static int _warnedOnce;

    private static AccessTools.FieldRef<T, TField>? TryCreateFieldRef<T, TField>(string name)
    {
        try
        {
            return AccessTools.FieldRefAccess<T, TField>(name);
        }
        catch (Exception ex)
        {
            LoaderLogger.Warn($"OnlineGuard: campo {typeof(T).Name}.{name} não encontrado ({ex.Message}).");
            return null;
        }
    }

    public static void SetActiveMatch(MatchSimulationController? controller)
    {
        // Chamado a cada Tick: evita alocar um WeakReference novo quando a partida não mudou.
        if (controller != null
            && _activeMatchRef != null
            && _activeMatchRef.TryGetTarget(out MatchSimulationController? current)
            && ReferenceEquals(current, controller))
        {
            return;
        }

        // Tick/Prepare de uma rodada já concluída não deve reativar a guarda (evita IsRemote "preso" após partida online).
        if (controller != null && CompletedMatches.TryGetValue(controller, out _))
        {
            return;
        }

        if (controller != null)
        {
            SubscribeCompletion(controller);
        }

        _activeMatchRef = controller == null
            ? null
            : new WeakReference<MatchSimulationController>(controller);
    }

    /// <summary>
    /// Chamado em MatchSimulationController.Start(): a rodada recomeça, então deixa de contar como concluída.
    /// </summary>
    public static void MarkStarted(MatchSimulationController? controller)
    {
        if (controller == null)
        {
            return;
        }

        CompletedMatches.Remove(controller);
        SetActiveMatch(controller);
    }

    private static void SubscribeCompletion(MatchSimulationController controller)
    {
        if (CompletionSubscribed.TryGetValue(controller, out _))
        {
            return;
        }

        CompletionSubscribed.AddOrUpdate(controller, Marker);
        try
        {
            controller.PostMatchCompleted += () => MarkCompleted(controller);
        }
        catch (Exception ex)
        {
            LoaderLogger.Warn($"OnlineGuard: não foi possível observar PostMatchCompleted ({ex.Message}).");
        }
    }

    private static void MarkCompleted(MatchSimulationController controller)
    {
        CompletedMatches.AddOrUpdate(controller, Marker);
        if (_activeMatchRef != null
            && _activeMatchRef.TryGetTarget(out MatchSimulationController? current)
            && ReferenceEquals(current, controller))
        {
            _activeMatchRef = null;
        }
    }

    public static MatchSimulationController? GetActiveMatchController()
    {
        if (_activeMatchRef != null && _activeMatchRef.TryGetTarget(out MatchSimulationController? controller))
        {
            return controller;
        }
        return null;
    }

    public static bool IsOnlineOrRemote()
    {
        try
        {
            if (GameSession.IsOnline)
            {
                return true;
            }

            OnlineService? online = OnlineService.Instance;
            if (online != null && (online.IsActive || online.Lobby != null || online.Replica != null))
            {
                return true;
            }

            if (GetActiveMatchController()?.IsRemote == true)
            {
                return true;
            }

            SysDict? save = GetActiveSaveData();
            if (save != null)
            {
                if (save.TryGetValue("online_accounts", out Variant accountsVar)
                    && accountsVar.VariantType == Variant.Type.Dictionary
                    && accountsVar.AsGodotDictionary<string, Variant>().Count > 0)
                {
                    return true;
                }

                if (save.TryGetValue("save_id", out Variant saveIdVar))
                {
                    string saveId = saveIdVar.AsString();
                    if (!string.IsNullOrEmpty(saveId) && MultiplayerSaves.Contains(saveId))
                    {
                        return true;
                    }
                }
            }

            SaveManager? sm = SaveManager.Instance;
            if (sm != null && SavePathRef != null)
            {
                string path = SavePathRef(sm);
                if (!string.IsNullOrEmpty(path))
                {
                    string fileId = Path.GetFileNameWithoutExtension(path);
                    if (!string.IsNullOrEmpty(fileId) && MultiplayerSaves.Contains(fileId))
                    {
                        return true;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            if (Interlocked.Exchange(ref _warnedOnce, 1) == 0)
            {
                LoaderLogger.Warn($"Erro na verificação Online/Remote (bloqueando por segurança): {ex.Message}");
            }
            return true;
        }

        return false;
    }

    private static SysDict? GetActiveSaveData()
    {
        SysDict? save = SaveManager.Instance?.SaveData;
        if (save != null && save.Count > 0)
        {
            return save;
        }

        SysDict? gmSave = GameManager.Instance?.CurrentSaveData;
        return gmSave != null && gmSave.Count > 0 ? gmSave : null;
    }
}
