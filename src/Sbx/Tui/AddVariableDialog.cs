using Sbx.Engine;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Sbx;

/// <summary>
/// Add variable (TUI spec): name, kind (<c>string</c>, <c>file</c>, <c>env</c>), value. Refuses an empty name, one with
/// <c>=</c>, or one already in the list.
/// </summary>
internal sealed class AddVariableDialog(Tui tui, IReadOnlyList<string> existing, Action<string, EnvValue> added) : TuiOverlay(tui)
{
    public const string TokenHint = "Give tokens through file or env, never as a string";
    static readonly string[] Kinds = ["string", "file", "env"];

    string name = "", value = "";
    int kind;
    string? error;
    TextField? nameField, valueField;
    View? kindRow;
    string focus = "name";
    string? restore;

    protected override int Width => 66;

    static string Hint(int kind) => kind switch
    {
        0 => TokenHint,
        1 => "file to read at each start",
        _ => "host env var to read at each start",
    };

    protected override void Fill(View box)
    {
        restore = focus;   // adding the views moves focus; Focus puts it back
        box.Add(Ui.Label("Add variable", 1, 0));
        box.Add(Ui.Label("Name", 1, 2), nameField = Ui.Field(name, 8, 2, Width - 11, Submit));
        box.Add(Ui.Label("Kind", 1, 3), kindRow = Ui.Row($"< {Kinds[kind]} >", 8, 3));
        box.Add(Ui.Label("Value", 1, 4), valueField = Ui.Field(value, 8, 4, Width - 11, Submit));
        box.Add(Ui.Label(Hint(kind), 8, 5));
        if (error is not null) box.Add(Ui.Label(error, 1, 7));
        box.Add(Ui.Label("Enter to add  Esc to cancel", 1, 9));
        Ui.Cycle(nameField, kindRow, valueField);
        nameField.HasFocusChanged += (_, e) => { if (e.NewValue) focus = "name"; };
        kindRow.HasFocusChanged += (_, e) => { if (e.NewValue) focus = "kind"; };
        valueField.HasFocusChanged += (_, e) => { if (e.NewValue) focus = "value"; };
    }

    public override void Focus() => ((restore ?? focus) switch { "kind" => kindRow, "value" => valueField, _ => nameField } as View)!.SetFocus();

    void Keep()
    {
        name = nameField!.Text;
        value = valueField!.Text;
    }

    public override bool OnKey(Key key)
    {
        if ((key == Key.CursorLeft || key == Key.CursorRight) && kindRow!.HasFocus)
        {
            Keep();
            kind = (kind + (key == Key.CursorRight ? 1 : Kinds.Length - 1)) % Kinds.Length;
            Rebuild();
            return true;
        }
        if (key == Key.Enter) { Submit(); return true; }
        return base.OnKey(key);
    }

    void Submit()
    {
        Keep();
        string n = name.Trim();
        error = n.Length == 0 ? "! Name is empty"
            : n.Contains('=') ? "! Name must not contain ="
            : existing.Contains(n, StringComparer.OrdinalIgnoreCase) ? $"! Already in the list: {n}"
            : null;
        if (error is not null) { Rebuild(); return; }
        Close();
        added(n, kind switch
        {
            0 => new EnvValue.Literal(value),
            1 => new EnvValue.File(value.Trim()),
            _ => new EnvValue.Env(value.Trim()),
        });
    }
}
