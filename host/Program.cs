using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace ShortDeck
{
  internal static class Program
  {
    [STAThread]
    private static void Main()
    {
      Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
      Application.EnableVisualStyles();
      Application.SetCompatibleTextRenderingDefault(false);
      Application.Run(new Shell());
    }
  }

  internal sealed class Shell : Form
  {
    const int WM_SETCURSOR = 0x0020;
    const int WM_MOUSEMOVE = 0x0200;
    const int WM_LBUTTONDOWN = 0x0201;
    const int WM_LBUTTONUP = 0x0202;
    const int WM_RBUTTONDOWN = 0x0204;
    const int WM_RBUTTONUP = 0x0205;
    const int WM_MBUTTONDOWN = 0x0207;
    const int WM_MBUTTONUP = 0x0208;
    const int WM_MOUSEWHEEL = 0x020A;
    const int WM_XBUTTONDOWN = 0x020B;
    const int WM_XBUTTONUP = 0x020C;
    const int WM_MOUSEHWHEEL = 0x020E;
    const int WM_MOUSELEAVE = 0x02A3;
    const int WM_NCLBUTTONDOWN = 0x00A1;
    const int WM_NCHITTEST = 0x0084;
    const int HTCLIENT = 1;
    const int HTCAPTION = 2;
    const int HTTRANSPARENT = -1;
    const int VK_LBUTTON = 0x01;
    const int SWP_NOZORDER = 0x0004;
    const int SWP_NOACTIVATE = 0x0010;
    const int WS_POPUP = unchecked((int)0x80000000);
    const int WS_VISIBLE = 0x10000000;
    const int WS_EX_TOOLWINDOW = 0x00000080;
    const int WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunName = "ShortDeck";
    const int D3D_DRIVER_HARDWARE = 1;
    const int D3D_DRIVER_WARP = 5;
    const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
    const uint D3D11_SDK_VERSION = 7;

    CoreWebView2CompositionController composition;
    CoreWebView2 web;
    IDCompositionDevice device;
    IDCompositionTarget target;
    object visual;
    IntPtr cursor;
    bool starting;
    bool dragging;
    bool inPlace;
    bool modalHit;
    bool ready;
    int generation;
    double scale = 1;
    double layoutScale = 1;
    double anchorPad = 48;
    double anchorLeft;
    double anchorTop;
    double anchorRight;
    double anchorBottom;
    double widgetCssW = 220;
    double widgetCssH = 160;
    double menuCssX;
    double menuCssY;
    double menuCssW;
    double menuCssH;
    Rectangle hitRect;
    Rectangle menuClient;
    Rectangle windowRect;
    RECT shownWork;
    bool hasWork;
    IntPtr hook;
    HookProc hookProc;
    NotifyIcon tray;
    Icon trayIcon;
    ToolStripMenuItem startupItem;
    ToolStripMenuItem exitItem;

    public Shell()
    {
      AutoScaleMode = AutoScaleMode.None;
      FormBorderStyle = FormBorderStyle.None;
      StartPosition = FormStartPosition.Manual;
      ShowInTaskbar = false;
      Text = "ShortDeck";
      Bounds = new Rectangle(80, 80, 320, 280);
      CreateTray();
    }

    protected override CreateParams CreateParams
    {
      get
      {
        var cp = base.CreateParams;
        cp.Style = WS_POPUP | WS_VISIBLE;
        cp.ExStyle |= WS_EX_NOREDIRECTIONBITMAP | WS_EX_TOOLWINDOW;
        cp.ExStyle &= ~0x00040000;
        return cp;
      }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
      base.OnHandleCreated(e);
      HookMouse();
      if (starting) return;
      starting = true;
      BeginInvoke(new Action(() =>
      {
        var task = InitAsync();
        task.ContinueWith(failed => BeginInvoke(new Action(() => Fail(failed.Exception))), TaskContinuationOptions.OnlyOnFaulted);
      }));
    }

    async Task InitAsync()
    {
      Environment.SetEnvironmentVariable("WEBVIEW2_DEFAULT_BACKGROUND_COLOR", "00000000");
      var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShortDeck", "webview2");
      Directory.CreateDirectory(folder);
      MigrateStorage(folder);
      var appFolder = PrepareApp();
      if (appFolder == null && !await WaitForPort())
      {
        Fail(new Exception("로컬 서버(127.0.0.1:4741)가 열리지 않았습니다."));
        return;
      }
      EnsureWebView2();

      CreateComposition();
      var options = new CoreWebView2EnvironmentOptions("--disable-features=ElasticOverscroll");
      var env = await CoreWebView2Environment.CreateAsync(null, folder, options);
      composition = await env.CreateCoreWebView2CompositionControllerAsync(Handle);
      composition.DefaultBackgroundColor = Color.FromArgb(0, 0, 0, 0);
      composition.RootVisualTarget = visual;
      device.Commit();
      composition.ShouldDetectMonitorScaleChanges = false;
      layoutScale = DpiScale();
      composition.RasterizationScale = layoutScale;
      composition.IsVisible = true;
      composition.CursorChanged += (sender, args) => UpdateCursor();
      FitBounds();
      web = composition.CoreWebView2;
      web.Settings.AreDefaultContextMenusEnabled = false;
      web.Settings.AreDevToolsEnabled = false;
      web.Settings.IsStatusBarEnabled = false;
      web.Settings.IsZoomControlEnabled = false;
      web.Settings.IsPinchZoomEnabled = false;
      web.Settings.AreBrowserAcceleratorKeysEnabled = false;
      web.WebMessageReceived += OnMessage;
      web.NavigationCompleted += (sender, args) =>
      {
        if (!args.IsSuccess) BeginInvoke(new Action(() => Fail(new Exception("위젯 페이지를 열지 못했습니다."))));
      };
      if (appFolder != null)
      {
        web.SetVirtualHostNameToFolderMapping("shortdeck.local", appFolder, CoreWebView2HostResourceAccessKind.Allow);
        web.Navigate("https://shortdeck.local/index.html?app=1");
      }
      else web.Navigate("http://127.0.0.1:4741/?app=1");
      MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
      ready = true;
      ShellDialog.Warm();
    }

    void CreateComposition()
    {
      int hr = D3D11CreateDevice(IntPtr.Zero, D3D_DRIVER_HARDWARE, IntPtr.Zero, D3D11_CREATE_DEVICE_BGRA_SUPPORT, IntPtr.Zero, 0, D3D11_SDK_VERSION, out IntPtr d3d, out _, out _);
      if (hr < 0)
        hr = D3D11CreateDevice(IntPtr.Zero, D3D_DRIVER_WARP, IntPtr.Zero, D3D11_CREATE_DEVICE_BGRA_SUPPORT, IntPtr.Zero, 0, D3D11_SDK_VERSION, out d3d, out _, out _);
      Check(hr, "그래픽 장치를 만들지 못했습니다.");
      var dxgiId = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
      Check(Marshal.QueryInterface(d3d, ref dxgiId, out IntPtr dxgi), "DXGI 장치를 얻지 못했습니다.");
      var deviceId = new Guid("C37EA93A-E7AA-450D-B16F-9746CB0407F3");
      Check(DCompositionCreateDevice(dxgi, ref deviceId, out IntPtr devicePtr), "컴포지션 장치를 만들지 못했습니다.");
      device = (IDCompositionDevice)Marshal.GetObjectForIUnknown(devicePtr);
      Marshal.Release(devicePtr);
      Check(device.CreateTargetForHwnd(Handle, 1, out IntPtr targetPtr), "컴포지션 대상을 만들지 못했습니다.");
      target = (IDCompositionTarget)Marshal.GetObjectForIUnknown(targetPtr);
      Marshal.Release(targetPtr);
      Check(device.CreateVisual(out IntPtr visualPtr), "컴포지션 비주얼을 만들지 못했습니다.");
      Check(target.SetRoot(visualPtr), "컴포지션 루트를 설정하지 못했습니다.");
      visual = Marshal.GetObjectForIUnknown(visualPtr);
      Marshal.Release(visualPtr);
    }

    void OnMessage(object sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
      JsonDocument doc;
      try { doc = JsonDocument.Parse(args.WebMessageAsJson); }
      catch { return; }
      using (doc)
      {
        var root = doc.RootElement;
        if (!root.TryGetProperty("op", out var opEl)) return;
        var op = opEl.GetString();
        if (op == "hello")
        {
          double dpi = DpiScale();
          Post(new { op = "ready", x = 160.0, y = 120.0, generation, dpi });
          PublishWork(160, 120);
          return;
        }
        if (op == "drag")
        {
          BeginDrag();
          return;
        }
        if (op == "close")
        {
          Close();
          return;
        }
        if (op == "startup-query" || op == "startup" || op == "lang")
        {
          string lang = JsonText(root, "lang");
          bool hasEnabled = root.TryGetProperty("enabled", out var enabled) && (enabled.ValueKind == JsonValueKind.True || enabled.ValueKind == JsonValueKind.False);
          bool turnOn = hasEnabled && enabled.ValueKind == JsonValueKind.True;
          BeginInvoke(new Action(() =>
          {
            if (!string.IsNullOrEmpty(lang)) ApplyTrayLanguage(lang);
            if (op == "startup" && hasEnabled) SetStartup(turnOn);
            SyncTrayStartup();
            if (op != "lang") Post(new { op = "startup", enabled = IsStartup() });
          }));
          return;
        }
        if (op == "pick" || op == "open")
        {
          string id = JsonText(root, "id");
          string kind = JsonText(root, "kind");
          string target = JsonText(root, "path");
          BeginInvoke(new Action(() => HandleHost(op, id, kind, target)));
          return;
        }
        if (op != "fit" || dragging) return;
        int gen = (int)Num(root, "generation");
        if (gen != generation) return;
        ApplyFit(root);
      }
    }

    void ApplyFit(JsonElement root)
    {
      anchorPad = Num(root, "pad");
      anchorLeft = Num(root, "left");
      anchorTop = Num(root, "top");
      anchorRight = Num(root, "right");
      anchorBottom = Num(root, "bottom");
      widgetCssW = Math.Max(1, Num(root, "w"));
      widgetCssH = Math.Max(1, Num(root, "h"));
      modalHit = Num(root, "modal") > 0;
      menuCssX = Num(root, "mx");
      menuCssY = Num(root, "my");
      menuCssW = Num(root, "mw");
      menuCssH = Num(root, "mh");
      double widgetX = Num(root, "x");
      double widgetY = Num(root, "y");
      double monitor = TargetScale(widgetX, widgetY);
      bool clamped = PlaceWidget(monitor, ref widgetX, ref widgetY);
      PublishWork((int)Math.Round(widgetX), (int)Math.Round(widgetY));
      if (!clamped) return;
      generation++;
      Post(new { op = "placed", x = widgetX, y = widgetY, generation, dpi = monitor });
    }

    bool PlaceWidget(double next, ref double widgetX, ref double widgetY)
    {
      if (inPlace) return false;
      inPlace = true;
      if (next < 0.5) next = 1;
      scale = next;
      layoutScale = next;
      int padPx = Round(anchorPad * next);
      int leftPx = Round(anchorLeft * next);
      int topPx = Round(anchorTop * next);
      int rightPx = Round(anchorRight * next);
      int bottomPx = Round(anchorBottom * next);
      int widgetW = Math.Max(1, Round(widgetCssW * next));
      int widgetH = Math.Max(1, Round(widgetCssH * next));
      int px = Round(widgetX) - padPx - leftPx;
      int py = Round(widgetY) - padPx - topPx;
      hitRect = new Rectangle(padPx + leftPx, padPx + topPx, widgetW, widgetH);
      bool clamped = ClampWidget(ref px, ref py, hitRect);
      if (clamped)
      {
        widgetX = px + padPx + leftPx;
        widgetY = py + padPx + topPx;
      }
      if (modalHit && menuCssW > 0 && menuCssH > 0)
      {
        menuClient = new Rectangle(Round(menuCssX * next), Round(menuCssY * next), Math.Max(1, Round(menuCssW * next)), Math.Max(1, Round(menuCssH * next)));
        menuClient.Inflate(Round(4 * next), Round(4 * next));
      }
      else menuClient = Rectangle.Empty;
      int pw = Math.Max(1, padPx + leftPx + widgetW + rightPx + padPx);
      int ph = Math.Max(1, padPx + topPx + widgetH + bottomPx + padPx);
      try { if (composition != null && Math.Abs(composition.RasterizationScale - next) > 0.01) composition.RasterizationScale = next; }
      catch (COMException) { }
      catch (InvalidOperationException) { }
      var bounds = new Rectangle(px, py, pw, ph);
      if (bounds != windowRect)
      {
        windowRect = bounds;
        SetWindowPos(Handle, IntPtr.Zero, px, py, pw, ph, SWP_NOZORDER | SWP_NOACTIVATE);
      }
      else windowRect = bounds;
      FitBounds();
      inPlace = false;
      return clamped;
    }

    double TargetScale(double x, double y)
    {
      var pt = new POINT { X = (int)Math.Round(x), Y = (int)Math.Round(y) };
      var monitor = MonitorFromPoint(pt, 2);
      uint dpiX, dpiY;
      if (monitor != IntPtr.Zero && GetDpiForMonitor(monitor, 0, out dpiX, out dpiY) == 0 && dpiX != 0) return dpiX / 96.0;
      return DpiScale();
    }

    bool ClampWidget(ref int windowX, ref int windowY, Rectangle widget)
    {
      var areas = WorkAreas();
      if (areas.Count == 0) return false;
      int left = windowX + widget.X;
      int top = windowY + widget.Y;
      int right = left + widget.Width;
      int bottom = top + widget.Height;
      foreach (var area in areas)
      {
        if (left < area.Right && right > area.Left && top < area.Bottom && bottom > area.Top) return false;
      }
      int cx = left + widget.Width / 2;
      int cy = top + widget.Height / 2;
      long best = long.MaxValue;
      RECT chosen = areas[0];
      foreach (var area in areas)
      {
        long dx = Distance(cx, area.Left, area.Right);
        long dy = Distance(cy, area.Top, area.Bottom);
        long score = dx * dx + dy * dy;
        if (score >= best) continue;
        best = score;
        chosen = area;
      }
      int nx = left;
      int ny = top;
      int boundLeft = chosen.Left;
      int boundTop = chosen.Top;
      int boundRight = chosen.Right;
      int boundBottom = chosen.Bottom;
      if (boundRight - boundLeft > widget.Width + 16)
      {
        boundLeft += 8;
        boundRight -= 8;
      }
      if (boundBottom - boundTop > widget.Height + 16)
      {
        boundTop += 8;
        boundBottom -= 8;
      }
      if (nx < boundLeft) nx = boundLeft;
      if (nx + widget.Width > boundRight) nx = Math.Max(boundLeft, boundRight - widget.Width);
      if (ny < boundTop) ny = boundTop;
      if (ny + widget.Height > boundBottom) ny = Math.Max(boundTop, boundBottom - widget.Height);
      if (nx == left && ny == top) return false;
      windowX += nx - left;
      windowY += ny - top;
      return true;
    }

    static long Distance(int value, int min, int max)
    {
      if (value < min) return min - value;
      if (value > max) return value - max;
      return 0;
    }

    List<RECT> WorkAreas()
    {
      var areas = new List<RECT>();
      EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr hdc, ref RECT rect, IntPtr data) =>
      {
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (GetMonitorInfo(monitor, ref info)) areas.Add(info.rcWork);
        return true;
      }, IntPtr.Zero);
      return areas;
    }

    void BeginDrag()
    {
      if (dragging || (GetAsyncKeyState(VK_LBUTTON) & 0x8000) == 0) return;
      dragging = true;
      ReleaseCapture();
      SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
      dragging = false;
      generation++;
      POINT cursor;
      RECT rect;
      if (!GetCursorPos(out cursor) || !GetWindowRect(Handle, out rect)) return;
      double used = layoutScale < 0.5 ? 1 : layoutScale;
      double widgetX = rect.Left + Round(anchorPad * used) + Round(anchorLeft * used);
      double widgetY = rect.Top + Round(anchorPad * used) + Round(anchorTop * used);
      double next = DpiScale();
      if (next < 0.5) next = used;
      double ratio = next / used;
      widgetX = cursor.X - (cursor.X - widgetX) * ratio;
      widgetY = cursor.Y - (cursor.Y - widgetY) * ratio;
      windowRect = new Rectangle(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
      if (widgetCssW > 0 && Math.Abs(next - used) > 0.01) PlaceWidget(next, ref widgetX, ref widgetY);
      Post(new { op = "placed", x = widgetX, y = widgetY, generation, dpi = next });
      PublishWork((int)Math.Round(widgetX), (int)Math.Round(widgetY));
    }

    void PublishWork(int x, int y)
    {
      var areas = WorkAreas();
      if (areas.Count == 0) return;
      RECT chosen = areas[0];
      bool inside = false;
      foreach (var area in areas)
      {
        if (x >= area.Left && x < area.Right && y >= area.Top && y < area.Bottom)
        {
          chosen = area;
          inside = true;
          break;
        }
      }
      if (!inside)
      {
        long best = long.MaxValue;
        foreach (var area in areas)
        {
          long dx = Distance(x, area.Left, area.Right);
          long dy = Distance(y, area.Top, area.Bottom);
          long score = dx * dx + dy * dy;
          if (score >= best) continue;
          best = score;
          chosen = area;
        }
      }
      if (hasWork && chosen.Left == shownWork.Left && chosen.Top == shownWork.Top && chosen.Right == shownWork.Right && chosen.Bottom == shownWork.Bottom) return;
      hasWork = true;
      shownWork = chosen;
      Post(new { op = "screen", left = chosen.Left, top = chosen.Top, right = chosen.Right, bottom = chosen.Bottom });
    }

    void DismissMenu()
    {
      if (!modalHit) return;
      Post(new { op = "dismiss" });
    }

    void HookMouse()
    {
      if (hook != IntPtr.Zero) return;
      hookProc = OnMouse;
      hook = SetWindowsHookEx(WH_MOUSE_LL, hookProc, IntPtr.Zero, 0);
    }

    void UnhookMouse()
    {
      if (hook == IntPtr.Zero) return;
      UnhookWindowsHookEx(hook);
      hook = IntPtr.Zero;
    }

    IntPtr OnMouse(int code, IntPtr wParam, IntPtr lParam)
    {
      if (code >= 0 && modalHit && ready)
      {
        int msg = (int)wParam;
        if (msg == WM_LBUTTONDOWN || msg == WM_RBUTTONDOWN || msg == WM_MBUTTONDOWN)
        {
          var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
          var pt = info.pt;
          ScreenToClient(Handle, ref pt);
          bool onWidget = !hitRect.IsEmpty && hitRect.Contains(pt.X, pt.Y);
          bool onMenu = !menuClient.IsEmpty && menuClient.Contains(pt.X, pt.Y);
          if (!onWidget && !onMenu) BeginInvoke(new Action(DismissMenu));
        }
      }
      return CallNextHookEx(hook, code, wParam, lParam);
    }

    void Post(object payload)
    {
      if (web == null) return;
      web.PostWebMessageAsJson(JsonSerializer.Serialize(payload));
    }

    void FitBounds()
    {
      if (composition == null) return;
      RECT rect;
      GetClientRect(Handle, out rect);
      int width = Math.Max(1, rect.Right);
      int height = Math.Max(1, rect.Bottom);
      composition.Bounds = new Rectangle(0, 0, width, height);
      SyncFocusWindow(width, height);
    }

    void SyncFocusWindow(int width, int height)
    {
      var child = FindWindowEx(Handle, IntPtr.Zero, "Chrome_WidgetWin_0", null);
      if (child == IntPtr.Zero) return;
      var ex = (long)GetWindowLongPtr(child, -20);
      const long transparent = 0x20;
      if ((ex & transparent) == 0) SetWindowLongPtr(child, -20, (IntPtr)(ex | transparent));
      SetWindowPos(child, IntPtr.Zero, 0, 0, width, height, SWP_NOZORDER | SWP_NOACTIVATE);
    }

    double DpiScale()
    {
      uint dpi = GetDpiForWindow(Handle);
      return dpi == 0 ? 1 : dpi / 96.0;
    }

    void UpdateCursor()
    {
      if (composition == null) return;
      var next = composition.Cursor;
      if (next == IntPtr.Zero) return;
      var copy = CopyIcon(next);
      if (copy == IntPtr.Zero) return;
      if (cursor != IntPtr.Zero) DestroyCursor(cursor);
      cursor = copy;
      SetCursor(cursor);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
      UnhookMouse();
      if (tray != null)
      {
        tray.Visible = false;
        tray.Dispose();
        tray = null;
      }
      if (trayIcon != null)
      {
        trayIcon.Dispose();
        trayIcon = null;
      }
      base.OnFormClosed(e);
    }

    protected override void WndProc(ref Message m)
    {
      if (m.Msg == WM_WINDOWPOSCHANGING && dragging && windowRect.Width > 0 && windowRect.Height > 0)
      {
        var pos = Marshal.PtrToStructure<WINDOWPOS>(m.LParam);
        pos.cx = windowRect.Width;
        pos.cy = windowRect.Height;
        Marshal.StructureToPtr(pos, m.LParam, false);
      }
      if (m.Msg == WM_NCHITTEST && ready && !dragging && !hitRect.IsEmpty)
      {
        var pt = PointFromLParam(m.LParam);
        ScreenToClient(Handle, ref pt);
        bool hit = hitRect.Contains(pt.X, pt.Y) || (modalHit && !menuClient.IsEmpty && menuClient.Contains(pt.X, pt.Y));
        m.Result = (IntPtr)(hit ? HTCLIENT : HTTRANSPARENT);
        return;
      }
      if (m.Msg == WM_SETCURSOR && cursor != IntPtr.Zero)
      {
        SetCursor(cursor);
        m.Result = (IntPtr)1;
        return;
      }
      if (m.Msg == 0x02E0)
      {
        if (!dragging && !inPlace && ready && widgetCssW > 0)
        {
          uint dpi = (uint)((int)m.WParam & 0xFFFF);
          double next = dpi == 0 ? DpiScale() : dpi / 96.0;
          if (Math.Abs(next - layoutScale) > 0.01)
          {
            generation++;
            RECT rect;
            if (GetWindowRect(Handle, out rect))
            {
              double widgetX = rect.Left + Round(anchorPad * layoutScale) + Round(anchorLeft * layoutScale);
              double widgetY = rect.Top + Round(anchorPad * layoutScale) + Round(anchorTop * layoutScale);
              PlaceWidget(next, ref widgetX, ref widgetY);
              Post(new { op = "placed", x = widgetX, y = widgetY, generation, dpi = next });
              PublishWork((int)Math.Round(widgetX), (int)Math.Round(widgetY));
            }
          }
        }
        return;
      }
      if (m.Msg == 0x0007 || (m.Msg == 0x0006 && ((int)m.WParam & 0xFFFF) != 0))
        MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
      if (ready && !dragging && IsMouse(m.Msg))
      {
        if (m.Msg == WM_LBUTTONDOWN || m.Msg == WM_RBUTTONDOWN || m.Msg == WM_MBUTTONDOWN)
          MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
        ForwardMouse(m);
      }
      base.WndProc(ref m);
    }

    void ForwardMouse(Message m)
    {
      if (composition == null) return;
      var kind = (CoreWebView2MouseEventKind)m.Msg;
      uint data = 0;
      var pt = PointFromLParam(m.LParam);
      if (m.Msg == WM_MOUSEWHEEL || m.Msg == WM_MOUSEHWHEEL)
      {
        data = (uint)(short)((long)m.WParam >> 16);
        ScreenToClient(Handle, ref pt);
      }
      else if (m.Msg == WM_XBUTTONDOWN || m.Msg == WM_XBUTTONUP)
      {
        data = (uint)((long)m.WParam >> 16);
      }
      var keys = (CoreWebView2MouseEventVirtualKeys)((int)m.WParam & 0xFFFF);
      try { composition.SendMouseInput(kind, keys, data, new Point(pt.X, pt.Y)); }
      catch (COMException) { }
      catch (InvalidCastException) { }
      if (m.Msg == WM_LBUTTONDOWN || m.Msg == WM_RBUTTONDOWN || m.Msg == WM_MBUTTONDOWN) SetCapture(Handle);
      if (m.Msg == WM_LBUTTONUP || m.Msg == WM_RBUTTONUP || m.Msg == WM_MBUTTONUP) ReleaseCapture();
    }

    static bool IsMouse(int msg)
    {
      return msg == WM_MOUSEMOVE || msg == WM_LBUTTONDOWN || msg == WM_LBUTTONUP || msg == 0x0203
        || msg == WM_RBUTTONDOWN || msg == WM_RBUTTONUP || msg == 0x0206
        || msg == WM_MBUTTONDOWN || msg == WM_MBUTTONUP || msg == 0x0209
        || msg == WM_MOUSEWHEEL || msg == WM_MOUSEHWHEEL
        || msg == WM_XBUTTONDOWN || msg == WM_XBUTTONUP || msg == 0x020D
        || msg == WM_MOUSELEAVE;
    }

    void MoveFocus(CoreWebView2MoveFocusReason reason)
    {
      try
      {
        var child = FindWindowEx(Handle, IntPtr.Zero, "Chrome_WidgetWin_0", null);
        if (child != IntPtr.Zero) SetFocus(child);
        composition?.MoveFocus(reason);
      }
      catch (InvalidOperationException) { }
      catch (COMException) { }
    }

    void Fail(Exception error)
    {
      var text = error == null ? "알 수 없는 오류" : error.GetBaseException().Message;
      MessageBox.Show(this, text, "ShortDeck", MessageBoxButtons.OK, MessageBoxIcon.Error);
      Close();
    }

    static void MigrateStorage(string folder)
    {
      try
      {
        var source = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShortDeck", "edge", "Default", "Local Storage");
        var dest = Path.Combine(folder, "EBWebView", "Default", "Local Storage");
        if (!Directory.Exists(source) || Directory.Exists(dest)) return;
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
          if (string.Equals(Path.GetFileName(file), "LOCK", StringComparison.OrdinalIgnoreCase)) continue;
          var rel = Path.GetRelativePath(source, file);
          var target = Path.Combine(dest, rel);
          Directory.CreateDirectory(Path.GetDirectoryName(target));
          File.Copy(file, target, false);
        }
      }
      catch { }
    }

    void CreateTray()
    {
      trayIcon = LoadTrayIcon();
      startupItem = new ToolStripMenuItem("Start with Windows", null, (sender, args) =>
      {
        SetStartup(!IsStartup());
        SyncTrayStartup();
        Post(new { op = "startup", enabled = IsStartup() });
      });
      exitItem = new ToolStripMenuItem("Exit", null, (sender, args) => Close());
      var menu = new ContextMenuStrip();
      menu.Items.Add(startupItem);
      menu.Items.Add(exitItem);
      tray = new NotifyIcon
      {
        Icon = trayIcon,
        Text = "ShortDeck",
        Visible = true,
        ContextMenuStrip = menu
      };
      tray.MouseClick += (sender, args) =>
      {
        if (args.Button != MouseButtons.Left) return;
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Show();
        SetForegroundWindow(Handle);
      };
      RefreshStartup();
      SyncTrayStartup();
    }

    static Icon LoadTrayIcon()
    {
      try
      {
        var path = ExePath();
        var extracted = string.IsNullOrEmpty(path) ? null : Icon.ExtractAssociatedIcon(path);
        if (extracted != null) return extracted;
      }
      catch (ArgumentException) { }
      return (Icon)SystemIcons.Application.Clone();
    }

    void ApplyTrayLanguage(string lang)
    {
      bool ko = lang == "ko";
      if (startupItem != null) startupItem.Text = ko ? "시작 프로그램" : "Start with Windows";
      if (exitItem != null) exitItem.Text = ko ? "종료" : "Exit";
    }

    void SyncTrayStartup()
    {
      if (startupItem != null) startupItem.Checked = IsStartup();
    }

    static string ExePath()
    {
      var path = Environment.ProcessPath;
      if (string.IsNullOrEmpty(path)) path = Application.ExecutablePath;
      return path;
    }

    static string StartupCommand()
    {
      return "\"" + ExePath() + "\"";
    }

    static bool IsStartup()
    {
      using var key = Registry.CurrentUser.OpenSubKey(RunKey, false);
      var value = key == null ? null : key.GetValue(RunName) as string;
      return !string.IsNullOrEmpty(value) && string.Equals(value.Trim(), StartupCommand(), StringComparison.OrdinalIgnoreCase);
    }

    static void SetStartup(bool enable)
    {
      using var key = Registry.CurrentUser.CreateSubKey(RunKey);
      if (key == null) return;
      if (enable) key.SetValue(RunName, StartupCommand());
      else key.DeleteValue(RunName, false);
    }

    static void RefreshStartup()
    {
      using var key = Registry.CurrentUser.OpenSubKey(RunKey, true);
      if (key == null) return;
      var value = key.GetValue(RunName) as string;
      if (string.IsNullOrEmpty(value)) return;
      var command = StartupCommand();
      if (!string.Equals(value.Trim(), command, StringComparison.OrdinalIgnoreCase)) key.SetValue(RunName, command);
    }

    void HandleHost(string op, string id, string kind, string target)
    {
      if (op == "pick")
      {
        string[] picked = null;
        UnhookMouse();
        try { picked = ShellDialog.Show(Handle, kind == "folder"); }
        finally { HookMouse(); }
        if (picked == null || picked.Length == 0)
        {
          Post(new { id, ok = true, cancelled = true });
          return;
        }
        var entries = new List<string>();
        foreach (var itemPath in picked)
        {
          if (!string.IsNullOrWhiteSpace(itemPath)) entries.Add(itemPath);
        }
        if (entries.Count == 0)
        {
          Post(new { id, ok = true, cancelled = true });
          return;
        }
        var described = entries.ConvertAll(itemPath => new { path = itemPath, name = Path.GetFileName(itemPath) });
        Post(new { id, ok = true, path = described[0].path, name = described[0].name, paths = described });
        return;
      }
      if (string.IsNullOrWhiteSpace(target) || (!File.Exists(target) && !Directory.Exists(target)))
      {
        Post(new { id, ok = false, error = "missing" });
        return;
      }
      var dir = Path.GetDirectoryName(target);
      AllowSetForegroundWindow(-1);
      long code = (long)ShellExecute(Handle, "open", target, null, string.IsNullOrEmpty(dir) ? null : dir, 1);
      Post(new { id, ok = code > 32, error = code > 32 ? null : "shell-" + code });
    }

    static string PrepareApp()
    {
      var assembly = Assembly.GetExecutingAssembly();
      using var stream = assembly.GetManifestResourceStream("ShortDeck.app.zip");
      if (stream == null) return null;
      using var memory = new MemoryStream();
      stream.CopyTo(memory);
      string hash;
      using (var sha = SHA256.Create()) hash = Convert.ToHexString(sha.ComputeHash(memory.ToArray()));
      var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShortDeck", "www");
      var stamp = Path.Combine(root, ".stamp");
      if (!File.Exists(stamp) || File.ReadAllText(stamp) != hash)
      {
        if (Directory.Exists(root)) Directory.Delete(root, true);
        Directory.CreateDirectory(root);
        memory.Position = 0;
        ZipFile.ExtractToDirectory(memory, root);
        File.WriteAllText(stamp, hash);
      }
      return root;
    }

    static void EnsureWebView2()
    {
      try
      {
        if (!string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString())) return;
      }
      catch (WebView2RuntimeNotFoundException) { }
      var assembly = Assembly.GetExecutingAssembly();
      using var stream = assembly.GetManifestResourceStream("ShortDeck.webview2.setup.exe");
      if (stream == null) throw new InvalidOperationException("Microsoft Edge WebView2 Runtime이 필요합니다.");
      var setup = Path.Combine(Path.GetTempPath(), "ShortDeck-WebView2Setup.exe");
      using (var file = File.Create(setup)) stream.CopyTo(file);
      using var proc = Process.Start(new ProcessStartInfo
      {
        FileName = setup,
        Arguments = "/silent /install",
        UseShellExecute = true
      });
      if (proc == null) throw new InvalidOperationException("WebView2 설치를 시작하지 못했습니다.");
      proc.WaitForExit();
      CoreWebView2Environment.GetAvailableBrowserVersionString();
    }

    static async Task<bool> WaitForPort()
    {
      for (var i = 0; i < 50; i++)
      {
        try
        {
          using var tcp = new System.Net.Sockets.TcpClient();
          await tcp.ConnectAsync("127.0.0.1", 4741);
          return true;
        }
        catch { await Task.Delay(200); }
      }
      return false;
    }

    static int Round(double value) => (int)Math.Round(value);
    static double Num(JsonElement root, string name, double fallback = 0)
    {
      return root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : fallback;
    }

    static string JsonText(JsonElement root, string name)
    {
      return root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    static POINT PointFromLParam(IntPtr lParam)
    {
      int v = lParam.ToInt32();
      return new POINT { X = (short)(v & 0xFFFF), Y = (short)((v >> 16) & 0xFFFF) };
    }

    static void Check(int hr, string message)
    {
      if (hr < 0) throw new InvalidOperationException(message + " (" + hr.ToString("X8") + ")");
    }

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct DCOMPOSITION_FRAME_STATISTICS
    {
      public long LastFrameTime;
      public uint RateNumerator;
      public uint RateDenominator;
      public long CurrentTime;
      public long TimeFrequency;
      public long NextEstimatedFrameTime;
    }

    [ComImport]
    [Guid("C37EA93A-E7AA-450D-B16F-9746CB0407F3")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDCompositionDevice
    {
      void Commit();
      void WaitForCommitCompletion();
      void GetFrameStatistics(out DCOMPOSITION_FRAME_STATISTICS stats);
      [PreserveSig] int CreateTargetForHwnd(IntPtr hwnd, int topmost, out IntPtr target);
      [PreserveSig] int CreateVisual(out IntPtr visual);
    }

    [ComImport]
    [Guid("eacdd04c-117e-4e17-88f4-d1b12b0e3d89")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDCompositionTarget
    {
      [PreserveSig] int SetRoot(IntPtr visual);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "ShellExecuteW")]
    static extern IntPtr ShellExecute(IntPtr hwnd, string operation, string file, string parameters, string directory, int show);

    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(int processId);

    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("d3d11.dll")]
    static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr levels, uint levelCount, uint sdkVersion, out IntPtr device, out int featureLevel, out IntPtr context);

    [DllImport("dcomp.dll")]
    static extern int DCompositionCreateDevice(IntPtr dxgiDevice, ref Guid iid, out IntPtr device);

    delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref RECT rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    struct MONITORINFO
    {
      public int cbSize;
      public RECT rcMonitor;
      public RECT rcWork;
      public uint dwFlags;
    }

    delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    struct MSLLHOOKSTRUCT
    {
      public POINT pt;
      public uint mouseData;
      public uint flags;
      public uint time;
      public IntPtr extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WINDOWPOS
    {
      public IntPtr hwnd;
      public IntPtr hwndInsertAfter;
      public int x;
      public int y;
      public int cx;
      public int cy;
      public uint flags;
    }

    const int WH_MOUSE_LL = 14;
    const int WM_WINDOWPOSCHANGING = 0x0046;

    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT point, uint flags);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int kind, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint threadId);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string windowName);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll")] static extern IntPtr SetFocus(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr hwnd, ref POINT point);
    [DllImport("user32.dll")] static extern IntPtr SetCapture(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr SetCursor(IntPtr cursor);
    [DllImport("user32.dll", EntryPoint = "CopyIcon")] static extern IntPtr CopyIcon(IntPtr cursor);
    [DllImport("user32.dll")] static extern bool DestroyCursor(IntPtr cursor);
  }

  internal static class ShellDialog
  {
    const uint ForceFileSystem = 0x40;
    const uint AllowMultiSelect = 0x200;
    const uint PathMustExist = 0x800;
    const uint FileMustExist = 0x1000;
    const uint PickFolders = 0x20;
    const uint FileSystemPath = 0x80058000;
    const int Cancelled = unchecked((int)0x800704C7);

    public static void Warm()
    {
      var thread = new Thread(() =>
      {
        try
        {
          var dialog = (IFileOpenDialog)new FileOpenDialog();
          dialog.GetOptions(out uint options);
          dialog.SetOptions(options | ForceFileSystem);
          Marshal.ReleaseComObject(dialog);
        }
        catch (COMException) { }
        catch (InvalidCastException) { }
      });
      thread.SetApartmentState(ApartmentState.STA);
      thread.IsBackground = true;
      thread.Start();
    }

    public static string[] Show(IntPtr owner, bool folders)
    {
      var dialog = (IFileOpenDialog)new FileOpenDialog();
      try
      {
        dialog.GetOptions(out uint options);
        options |= ForceFileSystem | AllowMultiSelect | PathMustExist;
        options |= folders ? PickFolders : FileMustExist;
        dialog.SetOptions(options);
        int hr = dialog.Show(owner);
        if (hr == Cancelled) return null;
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        dialog.GetResults(out var items);
        try
        {
          items.GetCount(out uint count);
          var paths = new List<string>();
          for (uint i = 0; i < count; i++)
          {
            items.GetItemAt(i, out var item);
            try
            {
              item.GetDisplayName(FileSystemPath, out IntPtr name);
              if (name != IntPtr.Zero)
              {
                var text = Marshal.PtrToStringUni(name);
                Marshal.FreeCoTaskMem(name);
                if (!string.IsNullOrWhiteSpace(text)) paths.Add(text);
              }
            }
            finally { Marshal.ReleaseComObject(item); }
          }
          return paths.ToArray();
        }
        finally { Marshal.ReleaseComObject(items); }
      }
      finally { Marshal.ReleaseComObject(dialog); }
    }

    [ComImport]
    [Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
    class FileOpenDialog { }

    [ComImport]
    [Guid("d57c7288-d4ad-4768-be02-9d969532d960")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOpenDialog
    {
      [PreserveSig] int Show(IntPtr parent);
      void SetFileTypes(uint count, IntPtr specs);
      void SetFileTypeIndex(uint index);
      void GetFileTypeIndex(out uint index);
      void Advise(IntPtr events, out uint cookie);
      void Unadvise(uint cookie);
      void SetOptions(uint options);
      void GetOptions(out uint options);
      void SetDefaultFolder(IntPtr item);
      void SetFolder(IntPtr item);
      void GetFolder(out IntPtr item);
      void GetCurrentSelection(out IntPtr item);
      void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
      void GetFileName(out IntPtr name);
      void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
      void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
      void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
      void GetResult(out IShellItem item);
      void AddPlace(IntPtr item, int fdap);
      void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string extension);
      void Close(int hr);
      void SetClientGuid(ref Guid guid);
      void ClearClientData();
      void SetFilter(IntPtr filter);
      void GetResults(out IShellItemArray items);
      void GetSelectedItems(out IShellItemArray items);
    }

    [ComImport]
    [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
      void BindToHandler(IntPtr bindCtx, ref Guid handler, ref Guid iid, out IntPtr result);
      void GetParent(out IShellItem parent);
      void GetDisplayName(uint form, out IntPtr name);
      void GetAttributes(uint mask, out uint attributes);
      void Compare(IShellItem other, uint hint, out int order);
    }

    [ComImport]
    [Guid("b63ea76d-1f85-456f-a19c-48159efa858b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemArray
    {
      void BindToHandler(IntPtr bindCtx, ref Guid handler, ref Guid iid, out IntPtr result);
      void GetPropertyStore(int flags, ref Guid iid, out IntPtr store);
      void GetPropertyDescriptionList(ref Guid key, ref Guid iid, out IntPtr list);
      void GetAttributes(int flags, uint mask, out uint attributes);
      void GetCount(out uint count);
      void GetItemAt(uint index, out IShellItem item);
      void EnumItems(out IntPtr enumerator);
    }
  }
}
