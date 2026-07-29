// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 - 现有控件玻璃附加行为
//
//   文件:       components/LiquidGlass.WinUI3/src/LiquidGlass.WinUI3/Controls/LiquidGlass.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows 11 专业版 Insider Preview（Build 29617）x86_64；.NET SDK 10.0.202；MSBuild 18.3.3；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

// 模块职责：以弱引用维护 XAML 元素注册和交互状态，不延长页面或窗口生命周期。

using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;

namespace LiquidGlass.WinUI3;

/// <summary>
/// Attached-property adapter that turns an existing XAML element into a
/// liquid-glass surface without replacing its control type.
/// </summary>
public static class LiquidGlass
{
    /// <summary>
    /// Identifies the attached property that registers an element as a glass
    /// surface.
    /// </summary>
    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(LiquidGlass),
            new PropertyMetadata(false, OnIsEnabledChanged));

    /// <summary>
    /// Identifies the attached built-in material preset property.
    /// </summary>
    public static readonly DependencyProperty PresetProperty =
        DependencyProperty.RegisterAttached(
            "Preset",
            typeof(LiquidGlassPreset),
            typeof(LiquidGlass),
            new PropertyMetadata(LiquidGlassPreset.Card, OnAppearanceChanged));

    /// <summary>
    /// Identifies the attached custom material property.
    /// </summary>
    public static readonly DependencyProperty MaterialProperty =
        DependencyProperty.RegisterAttached(
            "Material",
            typeof(LiquidGlassMaterial),
            typeof(LiquidGlass),
            new PropertyMetadata(null, OnAppearanceChanged));

    /// <summary>
    /// Identifies the attached glass clipping radius property.
    /// </summary>
    public static readonly DependencyProperty CornerRadiusProperty =
        DependencyProperty.RegisterAttached(
            "CornerRadius",
            typeof(CornerRadius),
            typeof(LiquidGlass),
            new PropertyMetadata(new CornerRadius(22d), OnAppearanceChanged));

    /// <summary>
    /// Identifies the attached pointer interaction property.
    /// </summary>
    public static readonly DependencyProperty IsInteractiveProperty =
        DependencyProperty.RegisterAttached(
            "IsInteractive",
            typeof(bool),
            typeof(LiquidGlass),
            new PropertyMetadata(false, OnAppearanceChanged));

    private static readonly ConditionalWeakTable<FrameworkElement, Registration> Registrations = new();

    /// <summary>Gets whether the element is registered as a glass surface.</summary>
    public static bool GetIsEnabled(DependencyObject element) =>
        (bool)element.GetValue(IsEnabledProperty);

    /// <summary>Registers or unregisters the element as a glass surface.</summary>
    public static void SetIsEnabled(DependencyObject element, bool value) =>
        element.SetValue(IsEnabledProperty, value);

    /// <summary>Gets the built-in material preset used by the element.</summary>
    public static LiquidGlassPreset GetPreset(DependencyObject element) =>
        (LiquidGlassPreset)element.GetValue(PresetProperty);

    /// <summary>Sets the built-in material preset used by the element.</summary>
    public static void SetPreset(DependencyObject element, LiquidGlassPreset value) =>
        element.SetValue(PresetProperty, value);

    /// <summary>Gets the optional custom material used by the element.</summary>
    public static LiquidGlassMaterial? GetMaterial(DependencyObject element) =>
        (LiquidGlassMaterial?)element.GetValue(MaterialProperty);

    /// <summary>Sets the optional custom material used by the element.</summary>
    public static void SetMaterial(DependencyObject element, LiquidGlassMaterial? value) =>
        element.SetValue(MaterialProperty, value);

    /// <summary>Gets the radius used to clip the element's glass surface.</summary>
    public static CornerRadius GetCornerRadius(DependencyObject element) =>
        (CornerRadius)element.GetValue(CornerRadiusProperty);

    /// <summary>Sets the radius used to clip the element's glass surface.</summary>
    public static void SetCornerRadius(DependencyObject element, CornerRadius value) =>
        element.SetValue(CornerRadiusProperty, value);

    /// <summary>Gets whether pointer input changes the glass optics.</summary>
    public static bool GetIsInteractive(DependencyObject element) =>
        (bool)element.GetValue(IsInteractiveProperty);

    /// <summary>Sets whether pointer input changes the glass optics.</summary>
    public static void SetIsInteractive(DependencyObject element, bool value) =>
        element.SetValue(IsInteractiveProperty, value);

    internal static LiquidGlassMaterial ResolveMaterial(
        FrameworkElement element) =>
        Registrations.TryGetValue(
            element,
            out Registration? registration)
            ? registration.ResolveMaterial()
            : (GetMaterial(element) ??
                LiquidGlassPresets.Get(GetPreset(element))).Normalize();

    internal static float GetInteraction(FrameworkElement element) =>
        Registrations.TryGetValue(element, out Registration? registration)
            ? registration.Interaction
            : 0f;

    private static void OnIsEnabledChanged(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs args)
    {
        if (dependencyObject is not FrameworkElement element)
        {
            return;
        }

        Registration registration = Registrations.GetValue(
            element,
            static item => new Registration(item));
        if ((bool)args.NewValue)
        {
            registration.Enable();
        }
        else
        {
            registration.Disable();
        }
    }

    private static void OnAppearanceChanged(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs args)
    {
        if (dependencyObject is FrameworkElement element &&
            Registrations.TryGetValue(element, out Registration? registration))
        {
            registration.Invalidate();
        }
    }

    private sealed class Registration
    {
        private readonly FrameworkElement _element;
        private LiquidGlassHost? _host;
        private LiquidGlassMaterial? _resolvedMaterial;
        private bool _enabled;
        private bool _wired;

        public Registration(FrameworkElement element)
        {
            _element = element;
        }

        public float Interaction { get; private set; }

        public void Enable()
        {
            _enabled = true;
            if (!_wired)
            {
                _element.Loaded += OnLoaded;
                _element.Unloaded += OnUnloaded;
                _element.PointerEntered += OnPointerEntered;
                _element.PointerExited += OnPointerExited;
                _element.PointerPressed += OnPointerPressed;
                _element.PointerReleased += OnPointerReleased;
                _element.PointerCanceled += OnPointerReleased;
                _wired = true;
            }

            if (_element.IsLoaded)
            {
                Register();
            }
        }

        public void Disable()
        {
            _enabled = false;
            _host?.UnregisterElement(_element);
            _host = null;
            Interaction = 0f;
        }

        public void Invalidate()
        {
            _resolvedMaterial = null;
            _host?.InvalidateSurfaces();
        }

        public LiquidGlassMaterial ResolveMaterial() =>
            _resolvedMaterial ??=
                (GetMaterial(_element) ??
                    LiquidGlassPresets.Get(
                        GetPreset(_element))).Normalize();

        private void OnLoaded(object sender, RoutedEventArgs args) => Register();

        private void OnUnloaded(object sender, RoutedEventArgs args)
        {
            _host?.UnregisterElement(_element);
            _host = null;
        }

        private void OnPointerEntered(object sender, object args) => SetInteraction(0.68f);

        private void OnPointerExited(object sender, object args) => SetInteraction(0f);

        private void OnPointerPressed(object sender, object args) => SetInteraction(1f);

        private void OnPointerReleased(object sender, object args) => SetInteraction(0.68f);

        private void Register()
        {
            if (!_enabled)
            {
                return;
            }

            LiquidGlassHost? host = LiquidGlassVisualTree.FindHost(_element);
            if (ReferenceEquals(_host, host))
            {
                return;
            }

            _host?.UnregisterElement(_element);
            _host = host;
            _host?.RegisterElement(_element);
        }

        private void SetInteraction(float value)
        {
            if (!GetIsInteractive(_element))
            {
                return;
            }

            Interaction = value;
            Invalidate();
        }
    }
}
