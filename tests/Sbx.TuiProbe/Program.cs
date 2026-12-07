// tuiprobe: full screen, shows "TUIPROBE <cols>x<rows>" and the keys typed so far; redraws on resize; q quits.
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

using IApplication app = Application.Create();
app.Init();
var window = new Window { Title = "tuiprobe" };
var size = new Label { X = 1, Y = 1 };
var typed = new Label { X = 1, Y = 3, Text = "typed: " };
window.Add(size, typed);
window.FrameChanged += (_, _) => size.Text = $"TUIPROBE {window.Frame.Width}x{window.Frame.Height}";
window.KeyDown += (_, key) =>
{
    if (key == Key.Q) { app.RequestStop(); key.Handled = true; return; }
    if (key.AsRune.Value is >= 'a' and <= 'z' or >= '0' and <= '9')
    {
        typed.Text += char.ConvertFromUtf32(key.AsRune.Value);
        key.Handled = true;
    }
};
app.Run(window);
window.Dispose();
