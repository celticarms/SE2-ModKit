using System.Runtime.InteropServices;
using SE2ML;

namespace SE2ML.Tools;

public sealed class ConsoleMod : IMod
{
    public void OnLoad(ModContext context)
    {
        var commands = new Commands(context);
        var thread = new Thread(() =>
        {
            try
            {
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException,true);
                Application.ThreadException += (_,e) => context.Log(e.Exception.ToString());
                using var window = new ConsoleWindow(commands, context.Stopping);
                _ = window.Handle;
                window.FormClosed += (_,_) => Application.ExitThread();
                context.Log("Console ready. Press F8 in SE2.");
                Application.Run();
            }
            catch (Exception ex) { context.Log($"Console failed: {ex}"); }
        }) { Name = "SE2ML console", IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (Environment.GetEnvironmentVariable("SE2ML_MANAGER_CHECK") == "1")
            context.WorldLoaded += _ => Task.Run(async () =>
            {
                await Task.Delay(15000, context.Stopping);
                if (!context.LoadedMods().SequenceEqual(["DevConsole", "HelloWorld"])) return;
                foreach (var line in new[] { "hello", "mods disable HelloWorld", "hello", "mods enable HelloWorld",
                    "hello", "mods reload HelloWorld", "hello", "mods list" })
                    context.Log($"Manager check {line} => {await commands.Execute(line, context.Stopping)}");
            });
        if (Environment.GetEnvironmentVariable("SE2ML_CONSOLE_CHECK") == "1")
            context.WorldLoaded += _ => Task.Run(async () => {
                await Task.Delay(21000, context.Stopping);
                foreach (var line in new[]{"mods","hello","grids","blocks 1 refinery","inspect 4787","inventory 4787","inspect"})
                {
                    try { context.Log($"{line} => {await commands.Execute(line).WaitAsync(TimeSpan.FromSeconds(5))}"); }
                    catch (Exception ex) { context.Log(ex.ToString()); }
                }
            });
    }
}

internal sealed class ConsoleWindow : Form
{
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 40 };
    private readonly RichTextBox output = new();
    private readonly TextBox input = new();
    private readonly List<string> history = [];
    private int cursor;
    private bool down, busy;
    private readonly Commands commands;
    private static readonly Color Aqua = Color.FromArgb(102,232,210);

    internal ConsoleWindow(Commands commands, CancellationToken stopping)
    {
        this.commands = commands;
        commands.OpenTerminal = (id, name, rows) =>
        {
            foreach (var form in OwnedForms.OfType<BlockTerminal>()) form.Close();
            new BlockTerminal(id, name, rows).Show(this);
        };
        VisibleChanged += (_, _) => { if (!Visible) foreach (var form in OwnedForms) form.Close(); };
        Text = "SE2ML  /  Developer Console";
        BackColor = Color.FromArgb(15,23,32);
        ForeColor = Color.FromArgb(219,230,241);
        Font = new Font("Consolas",11);
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(880,480);
        MinimumSize = new Size(620,330);
        Padding = new Padding(20,12,20,16);
        KeyPreview = true;
        var title = new Label { Text = "SE2ML    /    DEVELOPER CONSOLE                         F8   ·   ESC", ForeColor = Aqua, Dock = DockStyle.Top, Height = 38, TextAlign = ContentAlignment.MiddleLeft };
        output.Dock = DockStyle.Fill;
        output.ReadOnly = true;
        output.DetectUrls = false;
        output.BackColor = BackColor;
        output.ForeColor = ForeColor;
        output.BorderStyle = BorderStyle.None;
        input.Dock = DockStyle.Fill;
        input.BackColor = Color.FromArgb(30,45,60);
        input.ForeColor = Color.White;
        input.BorderStyle = BorderStyle.None;
        input.PlaceholderText = "Type a command and press Enter";
        var bar = new Panel { Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(12,12,12,8), BackColor = input.BackColor };
        bar.Controls.Add(input);
        bar.Controls.Add(new Label { Text = ">", Width = 24, ForeColor = Aqua, Dock = DockStyle.Left });
        Controls.Add(output);
        Controls.Add(title);
        Controls.Add(bar);
        Shown += (_, _) => Print(Commands.Help, ForeColor);
        input.KeyDown += InputKey;
        KeyDown += (_,e) => { if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; Hide(); } };
        FormClosing += (_,e) => { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
        Disposed += (_,_) => timer.Dispose();
        timer.Tick += (_,_) => {
            // Stop on the message thread even when the terminal has already closed the form handle.
            if (stopping.IsCancellationRequested) { timer.Stop(); Application.ExitThread(); return; }
            GetWindowThreadProcessId(GetForegroundWindow(),out var pid);
            int state = GetAsyncKeyState((int)Keys.F8);
            bool pressed = pid == Environment.ProcessId && (state & 0x8001) != 0;
            if (pressed && !down)
            {
                if (Visible) Hide();
                else OpenInspector();
            }
            down = pressed;
            if(Visible)
                foreach(var line in ConsoleOutput.Drain(32))
                    Print(line.Text,line.Severity switch
                    {
                        ConsoleSeverity.Debug => Color.Silver,
                        ConsoleSeverity.Warning => Color.Gold,
                        ConsoleSeverity.Error or ConsoleSeverity.Critical => Color.Salmon,
                        _ => ForeColor
                    });
        };
        timer.Start();
    }

    private void OpenInspector()
    {
        Show();
        Activate();
        input.Focus();
        if (!busy) _ = Run("inspect");
    }

    private void Print(string text,Color color)
    {
        if (output.TextLength > 120000) output.Clear();
        output.SelectionStart = output.TextLength;
        output.SelectionColor = color;
        output.AppendText(text.TrimEnd()+Environment.NewLine+Environment.NewLine);
        output.SelectionStart = output.TextLength;
        output.ScrollToCaret();
    }

    private void InputKey(object? sender,KeyEventArgs e)
    {
        if (e.KeyCode is not (Keys.Enter or Keys.Up or Keys.Down)) return;
        e.SuppressKeyPress = true;
        if (e.KeyCode != Keys.Enter)
        {
            cursor = Math.Clamp(cursor + (e.KeyCode == Keys.Up ? -1 : 1),0,history.Count);
            input.Text = cursor == history.Count ? "" : history[cursor];
            input.SelectionStart = input.TextLength;
            return;
        }
        var line = input.Text.Trim();
        if (busy || line.Length == 0) return;
        input.Clear();
        history.Add(line);
        if (history.Count > 100) history.RemoveAt(0);
        cursor = history.Count;
        _ = Run(line);
    }

    private async Task Run(string line)
    {
        if (line.Equals("clear",StringComparison.OrdinalIgnoreCase)) { output.Clear(); return; }
        busy = true;
        Print("> "+line,Aqua);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        try { Print(await commands.Execute(line, timeout.Token).WaitAsync(timeout.Token),ForeColor); }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            Print("Timed out after 6 seconds. Work may still be running.", Color.Salmon);
        }
        catch (Exception ex) { Print(ex.Message,Color.Salmon); }
        finally { busy = false; }
    }
}
