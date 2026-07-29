// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 - 可复用玻璃内容表面
//
//   文件:       components/LiquidGlass.WinUI3/src/LiquidGlass.WinUI3/Controls/LiquidGlassSurface.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows 11 专业版 Insider Preview（Build 29617）x86_64；.NET SDK 10.0.202；MSBuild 18.3.3；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LiquidGlass.WinUI3;

/// <summary>A reusable XAML content surface rendered as live liquid glass.</summary>
public sealed class LiquidGlassSurface : ContentControl
{
    /// <summary>
    /// Identifies the <see cref="Preset"/> dependency property.
    /// </summary>
    public static readonly DependencyProperty PresetProperty =
        DependencyProperty.Register(
            nameof(Preset),
            typeof(LiquidGlassPreset),
            typeof(LiquidGlassSurface),
            new PropertyMetadata(LiquidGlassPreset.Card, OnOpticsChanged));

    /// <summary>
    /// Identifies the <see cref="Material"/> dependency property.
    /// </summary>
    public static readonly DependencyProperty MaterialProperty =
        DependencyProperty.Register(
            nameof(Material),
            typeof(LiquidGlassMaterial),
            typeof(LiquidGlassSurface),
            new PropertyMetadata(null, OnOpticsChanged));

    /// <summary>
    /// Identifies the <see cref="IsInteractive"/> dependency property.
    /// </summary>
    public static readonly DependencyProperty IsInteractiveProperty =
        DependencyProperty.Register(
            nameof(IsInteractive),
            typeof(bool),
            typeof(LiquidGlassSurface),
            new PropertyMetadata(false, OnOpticsChanged));

    private LiquidGlassHost? _host;
    private LiquidGlassMaterial? _resolvedMaterial;

    /// <summary>Initializes a new reusable liquid-glass content surface.</summary>
    public LiquidGlassSurface()
    {
        DefaultStyleKey = typeof(LiquidGlassSurface);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        PointerEntered += (_, _) => SetInteraction(0.7f);
        PointerExited += (_, _) => SetInteraction(0f);
        PointerPressed += (_, _) => SetInteraction(1f);
        PointerReleased += (_, _) => SetInteraction(0.7f);
    }

    /// <summary>Gets or sets the built-in material role.</summary>
    public LiquidGlassPreset Preset
    {
        get => (LiquidGlassPreset)GetValue(PresetProperty);
        set => SetValue(PresetProperty, value);
    }

    /// <summary>
    /// Gets or sets a custom material that overrides <see cref="Preset"/>.
    /// </summary>
    public LiquidGlassMaterial? Material
    {
        get => (LiquidGlassMaterial?)GetValue(MaterialProperty);
        set => SetValue(MaterialProperty, value);
    }

    /// <summary>
    /// Gets or sets whether pointer input alters refraction and highlight.
    /// </summary>
    public bool IsInteractive
    {
        get => (bool)GetValue(IsInteractiveProperty);
        set => SetValue(IsInteractiveProperty, value);
    }

    internal LiquidGlassMaterial ResolvedMaterial =>
        _resolvedMaterial ??=
            (Material ?? LiquidGlassPresets.Get(Preset)).Normalize();

    internal float Interaction { get; private set; }

    private static void OnOpticsChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs args)
    {
        if (dependencyObject is LiquidGlassSurface surface)
        {
            surface._resolvedMaterial = null;
            surface._host?.InvalidateSurfaces();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        _host = LiquidGlassVisualTree.FindHost(this);
        _host?.RegisterSurface(this);
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        _host?.UnregisterSurface(this);
        _host = null;
    }

    private void SetInteraction(float value)
    {
        if (!IsInteractive)
        {
            return;
        }

        Interaction = value;
        _host?.InvalidateSurfaces();
    }
}
