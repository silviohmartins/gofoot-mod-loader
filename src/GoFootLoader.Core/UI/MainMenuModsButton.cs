using Godot;
using GoFootLoader.Runtime;

namespace GoFootLoader.UI;

internal static class MainMenuModsButton
{
    private const string ModsButtonName = "GoFootLoaderModsButton";
    private const float HoverShift = 8f;

    public static void AttachToActiveMainMenus(GameManager gameManager)
    {
        try
        {
            Node? root = gameManager.GetTree()?.Root;
            if (root == null)
            {
                return;
            }

            WalkAndAttach(root);
        }
        catch (Exception ex)
        {
            LoaderLogger.Warn($"Falha ao procurar MainMenu ativo no hot-attach: {ex.Message}");
        }
    }

    private static void WalkAndAttach(Node node)
    {
        if (node is MainMenu menu && GodotObject.IsInstanceValid(menu) && menu.IsInsideTree())
        {
            AttachTo(menu);
        }

        int count = node.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            Node? child = node.GetChild(i);
            if (child != null)
            {
                WalkAndAttach(child);
            }
        }
    }

    public static void AttachTo(MainMenu mainMenu)
    {
        if (!GodotObject.IsInstanceValid(mainMenu) || !mainMenu.IsInsideTree())
        {
            return;
        }

        try
        {
            Control? buttons = mainMenu.GetNodeOrNull<Control>("%Buttons");
            if (buttons != null && TryAttachInsideButtonsContainer(mainMenu, buttons))
            {
                LoaderLogger.Info("Botão 'Mods' anexado ao container %Buttons do MainMenu.");
                return;
            }

            AttachFallbackButton(mainMenu);
            LoaderLogger.Info("Botão 'Mods' anexado em modo fallback no MainMenu.");
        }
        catch (Exception ex)
        {
            LoaderLogger.Error("Falha ao injetar botão 'Mods' no MainMenu", ex);
        }
    }

    private static bool TryAttachInsideButtonsContainer(MainMenu mainMenu, Control buttons)
    {
        if (buttons.GetNodeOrNull<Button>(ModsButtonName) != null)
        {
            return true;
        }

        Button? template = FindTemplateButton(buttons);
        if (template == null)
        {
            return false;
        }

        // Duplicate(0) clona apenas a árvore visual/tema sem copiar conexões de sinais.
        if (template.Duplicate(0) is not Button modsButton)
        {
            return false;
        }

        modsButton.Name = ModsButtonName;
        modsButton.Visible = true;
        modsButton.Disabled = false;
        modsButton.AutoTranslateMode = Node.AutoTranslateModeEnum.Disabled;
        modsButton.TooltipText = BuildTooltipText();

        Label? primaryLabel = ConfigureClonedButtonVisuals(modsButton);

        buttons.AddChild(modsButton);
        int targetIndex = Math.Max(0, buttons.GetChildCount() - 2);
        buttons.MoveChild(modsButton, targetIndex);

        // Se PlayIntro() estiver animando os botões de transparente para branco, acompanha o fade-in.
        if (template.Modulate.A < 0.95f)
        {
            modsButton.Modulate = Colors.Transparent;
            Tween introTween = modsButton.CreateTween()
                .SetTrans(Tween.TransitionType.Sine)
                .SetEase(Tween.EaseType.Out);
            introTween.TweenProperty(modsButton, "modulate", Colors.White, 0.25).SetDelay(0.55);
        }
        else
        {
            modsButton.Modulate = Colors.White;
        }

        WireNativeHover(modsButton);

        modsButton.Pressed += () =>
        {
            ModsManagerModal.ToggleOrOpen(mainMenu, () =>
            {
                if (GodotObject.IsInstanceValid(modsButton))
                {
                    modsButton.TooltipText = BuildTooltipText();
                    if (primaryLabel != null && GodotObject.IsInstanceValid(primaryLabel))
                    {
                        primaryLabel.Text = BuildButtonLabel();
                    }
                    else if (!modsButton.HasNode("Content"))
                    {
                        modsButton.Text = BuildButtonLabel();
                    }
                }
            });
        };

        return true;
    }

    private static Button? FindTemplateButton(Control buttons)
    {
        Button? fallback = null;
        int childCount = buttons.GetChildCount();

        for (int i = 0; i < childCount; i++)
        {
            if (buttons.GetChild(i) is not Button btn)
            {
                continue;
            }

            string name = btn.Name.ToString();
            if (name.Contains("Continue", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Wishlist", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (btn.HasNode("Content"))
            {
                // Prefere botões intermediários (ex.: Carregar / Editor) em vez de Sair.
                if (!name.Contains("Exit", StringComparison.OrdinalIgnoreCase)
                    && !name.Contains("Quit", StringComparison.OrdinalIgnoreCase))
                {
                    return btn;
                }
                fallback ??= btn;
            }
            else
            {
                fallback ??= btn;
            }
        }

        return fallback;
    }

    private static Label? ConfigureClonedButtonVisuals(Button modsButton)
    {
        string labelText = BuildButtonLabel();
        Control? content = modsButton.GetNodeOrNull<Control>("Content");
        if (content == null)
        {
            modsButton.Text = labelText;
            return null;
        }

        modsButton.Text = string.Empty;
        List<Label> textLabels = new();
        CollectVisualChildren(content, textLabels);

        if (textLabels.Count == 0)
        {
            modsButton.Text = labelText;
            return null;
        }

        Label primary = textLabels[0];
        primary.AutoTranslateMode = Node.AutoTranslateModeEnum.Disabled;
        primary.Text = labelText;

        for (int i = 1; i < textLabels.Count; i++)
        {
            textLabels[i].AutoTranslateMode = Node.AutoTranslateModeEnum.Disabled;
            textLabels[i].Visible = false;
        }

        return primary;
    }

    private static void CollectVisualChildren(Node parent, List<Label> textLabels)
    {
        int count = parent.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            Node child = parent.GetChild(i);
            string childName = child.Name.ToString();

            if (child is TextureRect tex)
            {
                // Oculta ícone específico do botão clonado (ex.: pasta/editor) para não confundir.
                tex.Visible = false;
                continue;
            }

            if (child is Label lbl)
            {
                bool looksLikeIcon = childName.Contains("Icon", StringComparison.OrdinalIgnoreCase)
                    || (lbl.Text.Length == 1 && lbl.Text[0] >= 0xE000);

                if (looksLikeIcon)
                {
                    lbl.Visible = false;
                }
                else
                {
                    textLabels.Add(lbl);
                }
                continue;
            }

            if (child.GetChildCount() > 0)
            {
                CollectVisualChildren(child, textLabels);
            }
        }
    }

    private static void WireNativeHover(Button button)
    {
        Control? content = button.GetNodeOrNull<Control>("Content");
        if (content == null)
        {
            return;
        }

        float baseLeft = content.OffsetLeft;
        float baseRight = content.OffsetRight;
        Tween? currentTween = null;

        void Shift(float by)
        {
            if (!GodotObject.IsInstanceValid(content))
            {
                return;
            }

            currentTween?.Kill();
            currentTween = content.CreateTween()
                .SetParallel()
                .SetTrans(Tween.TransitionType.Sine)
                .SetEase(Tween.EaseType.Out);
            currentTween.TweenProperty(content, "offset_left", baseLeft + by, 0.15);
            currentTween.TweenProperty(content, "offset_right", baseRight + by, 0.15);
        }

        button.MouseEntered += () => Shift(HoverShift);
        button.MouseExited += () => Shift(0f);
        button.FocusEntered += () => Shift(HoverShift);
        button.FocusExited += () => Shift(0f);
    }

    private static void AttachFallbackButton(MainMenu mainMenu)
    {
        if (mainMenu.GetNodeOrNull<Button>(ModsButtonName) != null)
        {
            return;
        }

        var btn = new Button
        {
            Name = ModsButtonName,
            Text = BuildButtonLabel(),
            TooltipText = BuildTooltipText(),
            AutoTranslateMode = Node.AutoTranslateModeEnum.Disabled,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand
        };

        btn.SetAnchorsPreset(Control.LayoutPreset.BottomLeft);
        btn.OffsetLeft = 24;
        btn.OffsetTop = -64;
        btn.OffsetRight = 180;
        btn.OffsetBottom = -24;
        btn.AddThemeStyleboxOverride("normal", ModsManagerModal.CreateFlatBox(ModsManagerModal.PaletteSurface, ModsManagerModal.PaletteBorder, 6, 12, 6, 1));
        btn.AddThemeStyleboxOverride("hover", ModsManagerModal.CreateFlatBox(ModsManagerModal.PaletteSurfaceAlt, ModsManagerModal.PalettePositive, 6, 12, 6, 1));
        btn.AddThemeColorOverride("font_color", ModsManagerModal.PaletteText);

        btn.Pressed += () =>
        {
            ModsManagerModal.ToggleOrOpen(mainMenu, () =>
            {
                if (GodotObject.IsInstanceValid(btn))
                {
                    btn.Text = BuildButtonLabel();
                    btn.TooltipText = BuildTooltipText();
                }
            });
        };

        mainMenu.AddChild(btn);
    }

    internal static string BuildButtonLabel()
    {
        int total = ModHost.AllMods.Count;
        int loaded = ModHost.LoadedCount;
        int errors = ModHost.ErrorCount;

        if (total == 0)
        {
            return "Mods";
        }

        return errors > 0
            ? $"Mods ({loaded}/{total} · {errors}!)"
            : $"Mods ({loaded})";
    }

    private static string BuildTooltipText()
    {
        return $"GoFoot Mod Loader v{CoreBootstrap.LoaderVersion.ToString(3)} — " +
               $"{ModHost.LoadedCount} ativo(s), {ModHost.DisabledCount} desativado(s), {ModHost.ErrorCount} erro(s)";
    }
}
