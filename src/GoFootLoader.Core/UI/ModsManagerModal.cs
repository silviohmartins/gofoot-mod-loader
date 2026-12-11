using System.Diagnostics;
using Godot;
using GoFootLoader.Api;
using GoFootLoader.Runtime;

namespace GoFootLoader.UI;

internal static class ModsManagerModal
{
    private const string ModalNodeName = "GoFootLoaderModsModal";

    private static Control? _activeModal;
    private static bool _prevEscDown;
    private static Action? _escPollHandler;
    private static SceneTree? _boundTree;

    internal static Color PaletteBackground => TryUiColor(() => UiTheme.Background, new Color(0.06f, 0.09f, 0.16f, 0.97f));
    internal static Color PaletteSurface => TryUiColor(() => UiTheme.Surface, new Color(0.11f, 0.15f, 0.23f, 0.98f));
    internal static Color PaletteSurfaceAlt => TryUiColor(() => UiTheme.SurfaceAlt, new Color(0.15f, 0.21f, 0.30f, 1.0f));
    internal static Color PaletteBorder => TryUiColor(() => UiTheme.Border, new Color(0.24f, 0.32f, 0.44f, 0.90f));
    internal static Color PaletteText => TryUiColor(() => UiTheme.Text, new Color(0.95f, 0.97f, 0.99f, 1.0f));
    internal static Color PaletteMuted => TryUiColor(() => UiTheme.Muted, new Color(0.64f, 0.71f, 0.82f, 1.0f));
    internal static Color PalettePositive => TryUiColor(() => UiTheme.Positive, new Color(0.06f, 0.72f, 0.51f, 1.0f));
    internal static Color PaletteNegative => TryUiColor(() => UiTheme.Negative, new Color(0.86f, 0.24f, 0.24f, 1.0f));
    internal static Color PaletteWarning => TryUiColor(() => UiTheme.Warning, new Color(0.96f, 0.62f, 0.04f, 1.0f));
    internal static Color PaletteInfo => TryUiColor(() => UiTheme.Info, new Color(0.22f, 0.65f, 0.95f, 1.0f));

    public static void ToggleOrOpen(MainMenu parent, Action? onChanged = null)
    {
        if (_activeModal != null && GodotObject.IsInstanceValid(_activeModal))
        {
            CloseActiveModal();
            return;
        }

        Open(parent, onChanged);
    }

    private static void Open(MainMenu parent, Action? onChanged)
    {
        if (!GodotObject.IsInstanceValid(parent))
        {
            return;
        }

        Control overlay = new()
        {
            Name = ModalNodeName,
            MouseFilter = Control.MouseFilterEnum.Stop,
            AutoTranslateMode = Node.AutoTranslateModeEnum.Disabled,
            Theme = BuildTheme()
        };
        overlay.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        overlay.ZIndex = 100;

        // Fundo escurecido; clicar fora do card fecha o modal.
        var backdrop = new ColorRect
        {
            Color = new Color(0.02f, 0.04f, 0.08f, 0.76f),
            MouseFilter = Control.MouseFilterEnum.Stop
        };
        backdrop.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        backdrop.GuiInput += evt =>
        {
            if (evt is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left })
            {
                CloseActiveModal();
            }
        };
        overlay.AddChild(backdrop);

        var center = new CenterContainer
        {
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        center.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        overlay.AddChild(center);

        var dialog = new PanelContainer
        {
            CustomMinimumSize = new Vector2(760, 520),
            MouseFilter = Control.MouseFilterEnum.Stop
        };
        dialog.AddThemeStyleboxOverride("panel", CreatePanelStyle(PaletteBackground, PaletteBorder, 12, 18, 1));
        center.AddChild(dialog);

        var rootVBox = new VBoxContainer();
        rootVBox.AddThemeConstantOverride("separation", 12);
        dialog.AddChild(rootVBox);

        // Cabeçalho
        var headerRow = new HBoxContainer();
        headerRow.AddThemeConstantOverride("separation", 10);
        rootVBox.AddChild(headerRow);

        var titleCol = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        titleCol.AddThemeConstantOverride("separation", 2);
        headerRow.AddChild(titleCol);

        var titleLabel = new Label
        {
            Text = $"GoFoot Mod Loader v{CoreBootstrap.LoaderVersion.ToString(3)}"
        };
        titleLabel.AddThemeFontSizeOverride("font_size", 20);
        titleLabel.AddThemeColorOverride("font_color", PaletteText);
        titleCol.AddChild(titleLabel);

        string gameVer = string.IsNullOrWhiteSpace(CoreBootstrap.GameVersion)
            ? "desconhecida"
            : $"v{CoreBootstrap.GameVersion}";
        var summaryLabel = new Label
        {
            Text = BuildSummaryLine(gameVer)
        };
        summaryLabel.AddThemeFontSizeOverride("font_size", 13);
        summaryLabel.AddThemeColorOverride("font_color", PaletteMuted);
        titleCol.AddChild(summaryLabel);

        var closeXBtn = new Button
        {
            Text = "✕",
            CustomMinimumSize = new Vector2(36, 36),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand
        };
        closeXBtn.Pressed += CloseActiveModal;
        headerRow.AddChild(closeXBtn);

        // Banner de aviso de reinício (visível quando algum mod tiver enabled alterado)
        var restartBanner = new PanelContainer
        {
            Visible = ModHost.AllMods.Any(m => m.PendingRestart)
        };
        restartBanner.AddThemeStyleboxOverride(
            "panel",
            CreatePanelStyle(new Color(0.26f, 0.19f, 0.04f, 0.95f), PaletteWarning, 8, 10, 1));
        var restartLabel = new Label
        {
            Text = "Alterações em mod.json foram salvas. Reinicie o jogo para aplicar.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        restartLabel.AddThemeColorOverride("font_color", PaletteWarning);
        restartLabel.AddThemeFontSizeOverride("font_size", 13);
        restartBanner.AddChild(restartLabel);
        rootVBox.AddChild(restartBanner);

        if (CoreBootstrap.IsSafeMode)
        {
            var safeBanner = new PanelContainer();
            safeBanner.AddThemeStyleboxOverride(
                "panel",
                CreatePanelStyle(new Color(0.28f, 0.09f, 0.09f, 0.95f), PaletteNegative, 8, 10, 1));
            var safeLabel = new Label
            {
                Text = $"Modo Seguro ativo ({CoreBootstrap.SafeModeReason}). Nenhum mod foi carregado nesta sessão.",
                AutowrapMode = TextServer.AutowrapMode.WordSmart
            };
            safeLabel.AddThemeColorOverride("font_color", PaletteText);
            safeBanner.AddChild(safeLabel);
            rootVBox.AddChild(safeBanner);
        }

        // Lista com scroll
        var scroll = new ScrollContainer
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        rootVBox.AddChild(scroll);

        var listBox = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        listBox.AddThemeConstantOverride("separation", 10);
        scroll.AddChild(listBox);

        if (ModHost.AllMods.Count == 0)
        {
            var emptyCard = new PanelContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
            };
            emptyCard.AddThemeStyleboxOverride("panel", CreatePanelStyle(PaletteSurface, PaletteBorder, 8, 16, 1));
            var emptyLabel = new Label
            {
                Text = $"Nenhum mod encontrado em:\n{CoreBootstrap.ModsDir}\n\nColoque cada mod em uma subpasta com seu arquivo mod.json.",
                AutowrapMode = TextServer.AutowrapMode.WordSmart
            };
            emptyLabel.AddThemeColorOverride("font_color", PaletteMuted);
            emptyCard.AddChild(emptyLabel);
            listBox.AddChild(emptyCard);
        }
        else
        {
            foreach (ModLoadInfo mod in ModHost.AllMods)
            {
                listBox.AddChild(BuildModCard(mod, () =>
                {
                    restartBanner.Visible = ModHost.AllMods.Any(m => m.PendingRestart);
                    summaryLabel.Text = BuildSummaryLine(gameVer);
                    onChanged?.Invoke();
                }));
            }
        }

        // Rodapé
        var footerRow = new HBoxContainer();
        footerRow.AddThemeConstantOverride("separation", 10);
        rootVBox.AddChild(footerRow);

        var openFolderBtn = new Button
        {
            Text = "Abrir pasta mods",
            MouseDefaultCursorShape = Control.CursorShape.PointingHand
        };
        openFolderBtn.Pressed += () => OpenInShell(CoreBootstrap.ModsDir);
        footerRow.AddChild(openFolderBtn);

        var openLogBtn = new Button
        {
            Text = "Abrir loader.log",
            MouseDefaultCursorShape = Control.CursorShape.PointingHand
        };
        openLogBtn.Pressed += () => OpenInShell(LoaderLogger.LogPath);
        footerRow.AddChild(openLogBtn);

        var spacer = new Control
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        footerRow.AddChild(spacer);

        var closeBtn = new Button
        {
            Text = "Fechar",
            CustomMinimumSize = new Vector2(110, 34),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand
        };
        closeBtn.AddThemeStyleboxOverride("normal", CreateFlatBox(new Color(0.05f, 0.48f, 0.34f, 1f), PalettePositive, 6, 12, 6, 1));
        closeBtn.AddThemeStyleboxOverride("hover", CreateFlatBox(PalettePositive, PaletteText, 6, 12, 6, 1));
        closeBtn.Pressed += CloseActiveModal;
        footerRow.AddChild(closeBtn);

        _activeModal = overlay;
        overlay.TreeExited += UnbindEscapePolling;
        parent.AddChild(overlay);

        BindEscapePolling(parent.GetTree());
    }

    private static Control BuildModCard(ModLoadInfo mod, Action onToggled)
    {
        var card = new PanelContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };

        Color borderColor = mod.Status switch
        {
            ModLoadStatus.Failed or ModLoadStatus.Incompatible or ModLoadStatus.MissingDependency => PaletteNegative,
            ModLoadStatus.Loaded => new Color(PalettePositive.R, PalettePositive.G, PalettePositive.B, 0.55f),
            _ => PaletteBorder
        };

        card.AddThemeStyleboxOverride("panel", CreatePanelStyle(PaletteSurface, borderColor, 8, 12, 1));

        var outer = new VBoxContainer();
        outer.AddThemeConstantOverride("separation", 6);
        card.AddChild(outer);

        var topRow = new HBoxContainer();
        topRow.AddThemeConstantOverride("separation", 8);
        outer.AddChild(topRow);

        var infoCol = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        infoCol.AddThemeConstantOverride("separation", 2);
        topRow.AddChild(infoCol);

        var titleLine = new HBoxContainer();
        titleLine.AddThemeConstantOverride("separation", 8);
        infoCol.AddChild(titleLine);

        var nameLabel = new Label
        {
            Text = $"{mod.Manifest.DisplayName}  v{mod.Manifest.Version}"
        };
        nameLabel.AddThemeFontSizeOverride("font_size", 15);
        nameLabel.AddThemeColorOverride("font_color", PaletteText);
        titleLine.AddChild(nameLabel);

        titleLine.AddChild(CreateStatusPill(mod));
        titleLine.AddChild(CreateOnlinePill(mod.Manifest.AllowOnline));
        if (mod.SuspendedForOnline)
        {
            titleLine.AddChild(CreateBadge("SUSPENSO (ONLINE)", PaletteWarning));
        }

        var pendingBadge = CreateBadge("REINICIAR", PaletteWarning);
        pendingBadge.Visible = mod.PendingRestart;
        titleLine.AddChild(pendingBadge);

        string authorPart = string.IsNullOrWhiteSpace(mod.Manifest.Author) ? string.Empty : $" · por {mod.Manifest.Author}";
        string patchPart = mod.Status == ModLoadStatus.Loaded && mod.Kind == ModLoadKind.Managed
            ? $" · {mod.PatchedMethodCount} patch(es)"
            : string.Empty;

        var metaLabel = new Label
        {
            Text = $"{mod.Manifest.Id}{authorPart}{patchPart} · pasta: {mod.FolderName}"
        };
        metaLabel.AddThemeFontSizeOverride("font_size", 12);
        metaLabel.AddThemeColorOverride("font_color", PaletteMuted);
        infoCol.AddChild(metaLabel);

        // Toggle enabled (salvo direto no mod.json)
        bool canToggle = File.Exists(mod.Manifest.ManifestPath) && !mod.Manifest.Id.StartsWith("invalid:", StringComparison.Ordinal);
        var toggle = new CheckButton
        {
            Text = mod.CurrentEnabled ? "Ativado" : "Desativado",
            ButtonPressed = mod.CurrentEnabled,
            Disabled = !canToggle,
            MouseDefaultCursorShape = canToggle ? Control.CursorShape.PointingHand : Control.CursorShape.Arrow
        };
        toggle.Toggled += pressed =>
        {
            if (ModHost.ToggleModEnabled(mod, pressed, out string? error))
            {
                toggle.Text = pressed ? "Ativado" : "Desativado";
                pendingBadge.Visible = mod.PendingRestart;
                onToggled();
            }
            else
            {
                toggle.SetPressedNoSignal(!pressed);
                ModContextImpl.DispatchToast($"Erro ao salvar mod.json: {error}", ToastKind.Danger);
            }
        };
        topRow.AddChild(toggle);

        if (!string.IsNullOrWhiteSpace(mod.Manifest.Description))
        {
            var descLabel = new Label
            {
                Text = mod.Manifest.Description,
                AutowrapMode = TextServer.AutowrapMode.WordSmart
            };
            descLabel.AddThemeFontSizeOverride("font_size", 13);
            descLabel.AddThemeColorOverride("font_color", PaletteMuted);
            outer.AddChild(descLabel);
        }

        if (!string.IsNullOrWhiteSpace(mod.WarningMessage))
        {
            var warnBox = new PanelContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
            };
            warnBox.AddThemeStyleboxOverride(
                "panel",
                CreatePanelStyle(new Color(0.26f, 0.19f, 0.04f, 0.90f), PaletteWarning, 6, 8, 1));
            var warnLabel = new Label
            {
                Text = mod.WarningMessage,
                AutowrapMode = TextServer.AutowrapMode.WordSmart
            };
            warnLabel.AddThemeFontSizeOverride("font_size", 12);
            warnLabel.AddThemeColorOverride("font_color", PaletteWarning);
            warnBox.AddChild(warnLabel);
            outer.AddChild(warnBox);
        }

        if (!string.IsNullOrWhiteSpace(mod.ErrorMessage))
        {
            var errBox = new PanelContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
            };
            errBox.AddThemeStyleboxOverride(
                "panel",
                CreatePanelStyle(new Color(0.24f, 0.08f, 0.08f, 0.90f), PaletteNegative, 6, 8, 1));
            var errLabel = new Label
            {
                Text = mod.ErrorMessage,
                AutowrapMode = TextServer.AutowrapMode.WordSmart
            };
            errLabel.AddThemeFontSizeOverride("font_size", 12);
            errLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.80f, 0.80f, 1.0f));
            errBox.AddChild(errLabel);
            outer.AddChild(errBox);
        }

        return card;
    }

    private static Control CreateStatusPill(ModLoadInfo mod)
    {
        (string text, Color color) = mod.Status switch
        {
            ModLoadStatus.Loaded when mod.Kind == ModLoadKind.Legacy => ("ATIVO (LEGADO)", PaletteInfo),
            ModLoadStatus.Loaded => ("ATIVO", PalettePositive),
            ModLoadStatus.Disabled => ("DESATIVADO", PaletteMuted),
            ModLoadStatus.Incompatible => ("INCOMPATÍVEL", PaletteWarning),
            ModLoadStatus.MissingDependency => ("DEP. AUSENTE", PaletteWarning),
            ModLoadStatus.SkippedSafeMode => ("MODO SEGURO", PaletteWarning),
            ModLoadStatus.Pending => ("PENDENTE", PaletteMuted),
            _ => ("ERRO", PaletteNegative)
        };

        return CreateBadge(text, color);
    }

    private static Control CreateOnlinePill(bool allowOnline)
    {
        return allowOnline
            ? CreateBadge("Online OK", PaletteInfo)
            : CreateBadge("Offline", PaletteMuted);
    }

    private static Control CreateBadge(string text, Color accent)
    {
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride(
            "panel",
            CreateFlatBox(new Color(accent.R, accent.G, accent.B, 0.18f), new Color(accent.R, accent.G, accent.B, 0.70f), 4, 6, 2, 1));
        var lbl = new Label { Text = text };
        lbl.AddThemeFontSizeOverride("font_size", 11);
        lbl.AddThemeColorOverride("font_color", accent);
        panel.AddChild(lbl);
        return panel;
    }

    private static string BuildSummaryLine(string gameVer)
    {
        string entrySuffix = CoreBootstrap.EntryMode switch
        {
            "proxy" => " · via Proxy (winmm.dll)",
            "launcher" => " · via Launcher",
            _ => string.Empty
        };
        return $"GoFoot {gameVer} · {ModHost.LoadedCount} ativo(s) · {ModHost.DisabledCount} desativado(s) · {ModHost.ErrorCount} erro(s){entrySuffix}";
    }

    private static void CloseActiveModal()
    {
        UnbindEscapePolling();
        if (_activeModal != null && GodotObject.IsInstanceValid(_activeModal))
        {
            _activeModal.QueueFree();
        }
        _activeModal = null;
    }

    private static void BindEscapePolling(SceneTree? tree)
    {
        UnbindEscapePolling();
        if (tree == null)
        {
            return;
        }

        _prevEscDown = Input.IsKeyPressed(Key.Escape);
        _boundTree = tree;
        _escPollHandler = () =>
        {
            if (_activeModal == null || !GodotObject.IsInstanceValid(_activeModal))
            {
                UnbindEscapePolling();
                return;
            }

            bool escNow = Input.IsKeyPressed(Key.Escape);
            if (escNow && !_prevEscDown)
            {
                CloseActiveModal();
            }
            _prevEscDown = escNow;
        };
        tree.ProcessFrame += _escPollHandler;
    }

    private static void UnbindEscapePolling()
    {
        if (_boundTree != null && _escPollHandler != null)
        {
            try
            {
                _boundTree.ProcessFrame -= _escPollHandler;
            }
            catch
            {
            }
        }
        _boundTree = null;
        _escPollHandler = null;
    }

    private static void OpenInShell(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            LoaderLogger.Warn($"Falha ao abrir '{path}': {ex.Message}");
            ModContextImpl.DispatchToast($"Não foi possível abrir: {path}", ToastKind.Warning);
        }
    }

    private static Theme BuildTheme()
    {
        var theme = new Theme();
        theme.SetColor("font_color", "Label", PaletteText);
        theme.SetColor("font_color", "Button", PaletteText);
        theme.SetColor("font_hover_color", "Button", Colors.White);
        theme.SetColor("font_pressed_color", "Button", Colors.White);
        theme.SetColor("font_color", "CheckButton", PaletteText);
        theme.SetColor("font_hover_color", "CheckButton", Colors.White);
        theme.SetColor("font_pressed_color", "CheckButton", Colors.White);
        theme.SetColor("font_hover_pressed_color", "CheckButton", Colors.White);

        theme.SetFontSize("font_size", "Label", 14);
        theme.SetFontSize("font_size", "Button", 13);
        theme.SetFontSize("font_size", "CheckButton", 13);

        theme.SetStylebox("normal", "Button", CreateFlatBox(PaletteSurface, PaletteBorder, 6, 12, 6, 1));
        theme.SetStylebox("hover", "Button", CreateFlatBox(PaletteSurfaceAlt, PalettePositive, 6, 12, 6, 1));
        theme.SetStylebox("pressed", "Button", CreateFlatBox(PalettePositive, Colors.White, 6, 12, 6, 1));
        theme.SetStylebox("focus", "Button", CreateFlatBox(PaletteSurfaceAlt, PalettePositive, 6, 12, 6, 1));

        theme.SetStylebox("normal", "CheckButton", CreateFlatBox(PaletteSurfaceAlt, PaletteBorder, 6, 10, 5, 1));
        theme.SetStylebox("hover", "CheckButton", CreateFlatBox(PaletteSurfaceAlt, PalettePositive, 6, 10, 5, 1));
        theme.SetStylebox("pressed", "CheckButton", CreateFlatBox(new Color(0.06f, 0.24f, 0.19f, 1f), PalettePositive, 6, 10, 5, 1));
        theme.SetStylebox("hover_pressed", "CheckButton", CreateFlatBox(new Color(0.09f, 0.30f, 0.24f, 1f), PalettePositive, 6, 10, 5, 1));

        return theme;
    }

    internal static StyleBoxFlat CreatePanelStyle(Color bg, Color border, int radius, float margin, int borderWidth)
    {
        var box = new StyleBoxFlat
        {
            BgColor = bg,
            BorderColor = border
        };
        box.SetCornerRadiusAll(radius);
        box.SetBorderWidthAll(borderWidth);
        box.SetContentMarginAll(margin);
        return box;
    }

    internal static StyleBoxFlat CreateFlatBox(Color bg, Color border, int radius, float marginH, float marginV, int borderWidth)
    {
        var box = new StyleBoxFlat
        {
            BgColor = bg,
            BorderColor = border,
            ContentMarginLeft = marginH,
            ContentMarginRight = marginH,
            ContentMarginTop = marginV,
            ContentMarginBottom = marginV
        };
        box.SetCornerRadiusAll(radius);
        box.SetBorderWidthAll(borderWidth);
        return box;
    }

    private static Color TryUiColor(Func<Color> getter, Color fallback)
    {
        try
        {
            return getter();
        }
        catch
        {
            return fallback;
        }
    }
}
