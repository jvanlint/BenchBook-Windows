using BenchBook.Core.Kits;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace BenchBook.App.Views;

/// <summary>
/// A scale field (behaviour.md, "Scales", #117): when it's left, or Enter is
/// pressed, a bare number becomes "1:n" and "1/72" becomes "1:72", so what's
/// shown is what will be saved. <paramref name="leading"/> tidies only a scale
/// at the start of longer text, such as "48, Tamiya F-16C".
/// </summary>
internal static class ScaleField
{
    public static void Attach(TextBox box, bool leading = false)
    {
        void Tidy()
        {
            var tidied = leading ? ScaleText.NormalizedLeading(box.Text) : ScaleText.Normalized(box.Text);
            if (tidied != box.Text) box.Text = tidied;
        }
        box.LostFocus += (_, _) => Tidy();
        box.KeyDown += (_, e) => { if (e.Key == VirtualKey.Enter) Tidy(); };
    }
}
