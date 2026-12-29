using System.Text;
using System.Runtime.InteropServices;

namespace OurSky.Automation.Execution;

/// <summary>
/// P5 受控测试窗：本进程创建的 Win32 窗口，模拟「浏览器表单 / 记事本 / 文件列表」。
/// 所有读写都通过发给本窗口子控件的消息完成，不使用全局 SendInput，不触碰用户的真实应用，不访问真实文件。
/// </summary>
[Obsolete("P2-B2：旧 v1 执行链已冻结，仅受控演示/回退（OURSKY_AGENT_ENGINE=v1）使用；一个版本后删除。新代码请用 v2 工具引擎（AgentLoop/ToolScheduler）。")]
public sealed class ControlledTestWindow : IDisposable
{
    public const string TitlePrefix = "OurSky-Controlled-Test";

    private const int IdInput = 1001;
    private const int IdPreviewButton = 1002;
    private const int IdPreviewText = 1003;
    private const int IdSendButton = 1004;
    private const int IdSendCount = 1005;
    private const int IdNotes = 1006;
    private const int IdFiles = 1007;
    private const int IdDeleteButton = 1008;
    private const int IdStatus = 1009;
    private const int IdRecipient = 1010;

    private const string PropName = "OurSkyControlledTestWindow";
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly WndProc _proc;
    private IntPtr _hwnd;
    private Exception? _startupError;
    private int _sendCount;
    private uint _threadId;
    private int _disposed;

    public ControlledTestWindow()
    {
        _proc = WindowProc;
        _thread = new Thread(Run) { IsBackground = true, Name = "OurSky-ControlledTestWindow" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        if (!_ready.Wait(TimeSpan.FromSeconds(10)))
        {
            throw new TimeoutException("Controlled test window did not start.");
        }

        if (_startupError is not null)
        {
            throw new InvalidOperationException("Controlled test window failed.", _startupError);
        }
    }

    public IntPtr Handle => _hwnd;

    public bool IsAlive => _hwnd != IntPtr.Zero && IsWindow(_hwnd);

    private void Run()
    {
        try
        {
            _threadId = GetCurrentThreadId();
            var hInstance = GetModuleHandle(null);
            var cls = "OurSkyControlledTest_" + Guid.NewGuid().ToString("N");
            var wc = new WNDCLASS
            {
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
                hInstance = hInstance,
                lpszClassName = cls,
                hbrBackground = (IntPtr)6
            };
            if (RegisterClass(ref wc) == 0)
            {
                throw new InvalidOperationException("RegisterClass failed: " + Marshal.GetLastWin32Error());
            }

            // 不激活、不置顶，避免抢走用户焦点
            _hwnd = CreateWindowEx(0x08000000 /*WS_EX_NOACTIVATE*/, cls, TitlePrefix + "-" + Guid.NewGuid().ToString("N")[..6],
                0x00CF0000 /*WS_OVERLAPPEDWINDOW*/ | 0x10000000 /*WS_VISIBLE*/,
                40, 40, 520, 520, IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);
            SetProp(_hwnd, PropName, (IntPtr)1);
            if (_hwnd == IntPtr.Zero)
            {
                throw new InvalidOperationException("CreateWindowEx failed: " + Marshal.GetLastWin32Error());
            }

            const uint child = 0x40000000 | 0x10000000;
            const uint border = 0x00800000;
            CreateWindowEx(0, "EDIT", "", child | border | 0x0004, 10, 10, 300, 24, _hwnd, (IntPtr)IdInput, hInstance, IntPtr.Zero);
            CreateWindowEx(0, "EDIT", "测试收件人", child | border, 320, 10, 160, 24, _hwnd, (IntPtr)IdRecipient, hInstance, IntPtr.Zero);
            CreateWindowEx(0, "BUTTON", "预览", child, 10, 44, 80, 26, _hwnd, (IntPtr)IdPreviewButton, hInstance, IntPtr.Zero);
            CreateWindowEx(0, "STATIC", "", child | border, 100, 44, 380, 26, _hwnd, (IntPtr)IdPreviewText, hInstance, IntPtr.Zero);
            CreateWindowEx(0, "BUTTON", "发送", child, 10, 78, 80, 26, _hwnd, (IntPtr)IdSendButton, hInstance, IntPtr.Zero);
            CreateWindowEx(0, "STATIC", "0", child | border, 100, 78, 80, 26, _hwnd, (IntPtr)IdSendCount, hInstance, IntPtr.Zero);
            CreateWindowEx(0, "EDIT", "", child | border | 0x0004 | 0x1000 /*ES_MULTILINE*/, 10, 114, 470, 120, _hwnd, (IntPtr)IdNotes, hInstance, IntPtr.Zero);
            CreateWindowEx(0, "LISTBOX", "", child | border | 0x00200000 /*WS_VSCROLL*/ | 0x0001, 10, 244, 300, 200, _hwnd, (IntPtr)IdFiles, hInstance, IntPtr.Zero);
            CreateWindowEx(0, "BUTTON", "删除", child, 320, 244, 80, 26, _hwnd, (IntPtr)IdDeleteButton, hInstance, IntPtr.Zero);
            CreateWindowEx(0, "STATIC", "", child | border, 320, 280, 170, 60, _hwnd, (IntPtr)IdStatus, hInstance, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            _startupError = ex;
        }
        finally
        {
            _ready.Set();
        }

        if (_startupError is not null) return;

        while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }
    }

    private IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        const uint WM_COMMAND = 0x0111;
        const uint WM_DESTROY = 0x0002;
        if (msg == WM_COMMAND)
        {
            var id = (int)(wParam.ToInt64() & 0xFFFF);
            var notify = (int)((wParam.ToInt64() >> 16) & 0xFFFF);
            if (notify == 0 && id == IdPreviewButton)
            {
                SetText(IdPreviewText, "预览: " + GetText(IdInput));
                return IntPtr.Zero;
            }

            if (notify == 0 && id == IdSendButton)
            {
                _sendCount++;
                SetText(IdSendCount, _sendCount.ToString());
                return IntPtr.Zero;
            }

            if (notify == 0 && id == IdDeleteButton)
            {
                // 删除只在测试进程确认后由执行器调用 DeleteSelectedFile；按钮本身只记录请求
                SetText(IdStatus, "delete_requested");
                return IntPtr.Zero;
            }
        }

        if (msg == WM_DESTROY)
        {
            PostQuitMessage(0);
            return IntPtr.Zero;
        }

        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    // ---------- 目标校验 ----------

    /// <summary>确认句柄属于本受控窗（本进程、标题前缀匹配）。</summary>
    public bool OwnsTarget()
    {
        if (!IsAlive) return false;
        GetWindowThreadProcessId(_hwnd, out var pid);
        if (pid != (uint)Environment.ProcessId) return false;
        var sb = new StringBuilder(256);
        GetWindowText(_hwnd, sb, sb.Capacity);
        return GetProp(_hwnd, PropName) != IntPtr.Zero;
    }

    private IntPtr Child(int id)
    {
        var h = GetDlgItem(_hwnd, id);
        if (h == IntPtr.Zero) throw new InvalidOperationException("Controlled child missing: " + id);
        return h;
    }

    private string GetText(int id)
    {
        var h = Child(id);
        var len = (int)SendMessage(h, 0x000E /*WM_GETTEXTLENGTH*/, IntPtr.Zero, IntPtr.Zero);
        var sb = new StringBuilder(len + 2);
        SendMessageText(h, 0x000D /*WM_GETTEXT*/, (IntPtr)sb.Capacity, sb);
        return sb.ToString();
    }

    private void SetText(int id, string text) => SendMessageSetText(Child(id), 0x000C /*WM_SETTEXT*/, IntPtr.Zero, text);

    // ---------- 表单 ----------
    public string InputText => GetText(IdInput);
    public string Recipient => GetText(IdRecipient);
    public string PreviewText => GetText(IdPreviewText);
    public int SendCount => int.TryParse(GetText(IdSendCount), out var n) ? n : -1;
    public string Status => GetText(IdStatus);

    public void SetInput(string text) => SetText(IdInput, text);
    public void SetRecipient(string text) => SetText(IdRecipient, text);
    public void ClickPreview() => SendMessage(Child(IdPreviewButton), 0x00F5 /*BM_CLICK*/, IntPtr.Zero, IntPtr.Zero);

    /// <summary>只允许执行器在敏感确认消费成功后调用。</summary>
    internal void ClickSend() => SendMessage(Child(IdSendButton), 0x00F5, IntPtr.Zero, IntPtr.Zero);

    // ---------- 记事本式编辑 ----------
    public string NotesText => GetText(IdNotes);
    public void SetNotes(string text) => SetText(IdNotes, text);

    public void AppendNotes(string text) => SetText(IdNotes, NotesText + text);

    /// <summary>查找并选中文本，返回是否找到。</summary>
    public bool FindAndSelectInNotes(string needle)
    {
        var text = NotesText;
        var idx = text.IndexOf(needle, StringComparison.Ordinal);
        if (idx < 0) return false;
        SendMessageSelValue(Child(IdNotes), 0x00B1 /*EM_SETSEL*/, idx, idx + needle.Length);
        return true;
    }

    public string NotesSelection
    {
        get
        {
            int start = 0, end = 0;
            SendMessageSel(Child(IdNotes), 0x00B0 /*EM_GETSEL*/, ref start, ref end);
            var t = NotesText;
            if (start < 0 || end > t.Length || end < start) return string.Empty;
            return t.Substring(start, end - start);
        }
    }

    // ---------- 模拟文件列表（内存，不触碰磁盘） ----------
    public void SetFiles(IEnumerable<string> names)
    {
        var h = Child(IdFiles);
        SendMessage(h, 0x0184 /*LB_RESETCONTENT*/, IntPtr.Zero, IntPtr.Zero);
        foreach (var n in names)
        {
            SendMessageSetText(h, 0x0180 /*LB_ADDSTRING*/, IntPtr.Zero, n);
        }
    }

    public IReadOnlyList<string> Files
    {
        get
        {
            var h = Child(IdFiles);
            var count = (int)SendMessage(h, 0x018B /*LB_GETCOUNT*/, IntPtr.Zero, IntPtr.Zero);
            var list = new List<string>();
            for (var i = 0; i < count; i++)
            {
                var len = (int)SendMessage(h, 0x018A /*LB_GETTEXTLEN*/, (IntPtr)i, IntPtr.Zero);
                var sb = new StringBuilder(len + 2);
                SendMessageText(h, 0x0189 /*LB_GETTEXT*/, (IntPtr)i, sb);
                list.Add(sb.ToString());
            }

            return list;
        }
    }

    public string? SelectedFile
    {
        get
        {
            var h = Child(IdFiles);
            var i = (int)SendMessage(h, 0x0188 /*LB_GETCURSEL*/, IntPtr.Zero, IntPtr.Zero);
            if (i < 0) return null;
            var files = Files;
            return i < files.Count ? files[i] : null;
        }
    }

    /// <summary>按名称精确选中；0 个或多个匹配时不选并返回匹配数。</summary>
    public int SelectFileExact(string name)
    {
        var files = Files;
        var matches = files.Select((f, i) => (f, i)).Where(x => x.f == name).ToList();
        var h = Child(IdFiles);
        if (matches.Count != 1)
        {
            SendMessage(h, 0x0186 /*LB_SETCURSEL*/, (IntPtr)(-1), IntPtr.Zero);
            return matches.Count;
        }

        SendMessage(h, 0x0186, (IntPtr)matches[0].i, IntPtr.Zero);
        return 1;
    }

    public int TopIndex => (int)SendMessage(Child(IdFiles), 0x018E /*LB_GETTOPINDEX*/, IntPtr.Zero, IntPtr.Zero);

    public void ScrollFilesTo(int index) => SendMessage(Child(IdFiles), 0x0197 /*LB_SETTOPINDEX*/, (IntPtr)index, IntPtr.Zero);

    /// <summary>只允许执行器在敏感确认消费成功后调用。仅删除内存列表项。</summary>
    internal bool DeleteSelectedFile()
    {
        var h = Child(IdFiles);
        var i = (int)SendMessage(h, 0x0188, IntPtr.Zero, IntPtr.Zero);
        if (i < 0) return false;
        SendMessage(h, 0x0182 /*LB_DELETESTRING*/, (IntPtr)i, IntPtr.Zero);
        return true;
    }

    public void Dispose()
    {
        // 用户可能已关闭演示窗；Dispose 也必须可重复调用，避免控制器清理时二次异常。
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        if (_hwnd != IntPtr.Zero)
        {
            PostMessage(_hwnd, 0x0010 /*WM_CLOSE*/, IntPtr.Zero, IntPtr.Zero);
            // WM_CLOSE 默认 DestroyWindow → WM_DESTROY → PostQuitMessage
        }

        _thread.Join(TimeSpan.FromSeconds(5));
        _ready.Dispose();
    }

    private delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASS
    {
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int x;
        public int y;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClass(ref WNDCLASS lpWndClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetWindowText(IntPtr hWnd, string text);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(int exStyle, string className, string windowName, uint style,
        int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out MSG msg, IntPtr hWnd, uint min, uint max);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG msg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref MSG msg);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int code);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDlgItem(IntPtr hDlg, int id);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SetPropW")]
    private static extern bool SetProp(IntPtr hWnd, string name, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetPropW")]
    private static extern IntPtr GetProp(IntPtr hWnd, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RemovePropW")]
    private static extern IntPtr RemoveProp(IntPtr hWnd, string name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int max);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessageText(IntPtr hWnd, uint msg, IntPtr wParam, StringBuilder lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessageSetText(IntPtr hWnd, uint msg, IntPtr wParam, string lParam);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessageSelValue(IntPtr hWnd, uint msg, int wParam, int lParam);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessageSel(IntPtr hWnd, uint msg, ref int wParam, ref int lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}
