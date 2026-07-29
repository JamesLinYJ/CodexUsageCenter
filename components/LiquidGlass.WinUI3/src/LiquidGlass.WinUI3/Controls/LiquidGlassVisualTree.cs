// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 - 玻璃宿主视觉树定位
//
//   文件:       components/LiquidGlass.WinUI3/src/LiquidGlass.WinUI3/Controls/LiquidGlassVisualTree.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows 11 专业版 Insider Preview（Build 29617）x86_64；.NET SDK 10.0.202；MSBuild 18.3.3；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace LiquidGlass.WinUI3;

internal static class LiquidGlassVisualTree
{
    public static LiquidGlassHost? FindHost(DependencyObject element)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is LiquidGlassHost host)
            {
                return host;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }
}
