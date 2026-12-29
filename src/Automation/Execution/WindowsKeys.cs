using System.Runtime.InteropServices;

namespace OurSky.Automation.Execution;

internal static class WindowsKeys
{
    private static readonly Dictionary<string, ushort> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Ctrl"]=17, ["Shift"]=16, ["Alt"]=18, ["Tab"]=9, ["Enter"]=13, ["Return"]=13, ["Backspace"]=8,
        ["Space"]=32, ["PageUp"]=33, ["PageDown"]=34, ["End"]=35, ["Home"]=36, ["Left"]=37,
        ["Up"]=38, ["Right"]=39, ["Down"]=40, ["Delete"]=46, ["Del"]=46, ["F2"]=113, ["F3"]=114,
        ["F4"]=115, ["F5"]=116, ["F6"]=117, ["F11"]=122, ["Plus"]=187, ["Minus"]=189
    };

    internal static ushort[]? Parse(string chord)
    {
        var tokens = chord.Split('+', StringSplitOptions.TrimEntries);
        if (tokens.Length is < 1 or > 3) return null;
        var codes = new List<ushort>();
        for (var i = 0; i < tokens.Length; i++)
        {
            var word = tokens[i].ToUpperInvariant();
            if (!Names.TryGetValue(word, out var code))
            {
                if (word.Length != 1 || !char.IsAsciiLetterOrDigit(word[0]) || i == 0) return null;
                code = word[0];
            }
            if (codes.Contains(code) || (code is 16 or 17 or 18) != (i < tokens.Length - 1)) return null;
            codes.Add(code);
        }
        if (codes.Contains(18) && codes.Contains(17) || codes.Contains(18) && codes[^1] == 9) return null;
        return codes.ToArray();
    }

    internal static async Task SendAsync(ComputerStep step, Func<bool> valid, MousePriority mouse, CancellationToken token)
    {
        if (step.Kind == "Hotkey")
        {
            var keys = Parse(step.Value!) ?? throw new InvalidOperationException("无法识别组合键。");
            Send(keys.Select(k => Key(k, 0, 0)).Concat(keys.Reverse().Select(k => Key(k, 0, 2))).ToArray(), valid, token);
            return;
        }
        foreach (var part in step.Value!.Chunk(24))
        {
            await mouse.WaitAsync(token);
            var input = part.SelectMany(c => new[] { Key(0, c, 4), Key(0, c, 6) }).ToArray();
            Send(input, valid, token);
            await Task.Delay(18, token);
        }
    }

    private static void Send(Input[] batch, Func<bool> valid, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!valid() || new[] { 16, 17, 18, 91, 92 }.Any(k => GetAsyncKeyState(k) < 0))
            throw new InvalidOperationException("焦点或按键状态已变化，已停止后续输入。");
        token.ThrowIfCancellationRequested();
        if (SendInput((uint)batch.Length, batch, Marshal.SizeOf<Input>()) != batch.Length)
            throw new InvalidOperationException("Windows 未完整接收输入，已停止且不会自动重放。");
    }

    private static Input Key(ushort key, ushort scan, uint flags) =>
        new() { Type = 1, KeyCode = key, Scan = scan, Flags = flags };

    // x64 INPUT 的 union 位于偏移 8，含 32 字节 MOUSEINPUT。
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort KeyCode;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint Flags;
    }
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] input, int size);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
}
