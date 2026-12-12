namespace Quickstart.UI;

using Quickstart.Core;
using Quickstart.Utils;

/// <summary>Coordinates a transient file list with a separate, reusable preview window.</summary>
internal sealed class ResultPreview
{
    private readonly Form _host;
    private readonly ListView _list;
    private readonly FilePreviewPopup _window;
    private readonly Label _status;
    private readonly Action<FileSearchResult> _remember;
    private readonly System.Windows.Forms.Timer _activationCheck = new() { Interval = 80 };
    private bool _restoreTopMost;
    private bool _warm;
    private string? _warning;

    public ResultPreview(Form host, ListView list, FilePreviewPopup window, Label status,
        Action<FileSearchResult> remember, Action separate)
    {
        _host = host;
        _list = list;
        _window = window;
        _status = status;
        _remember = remember;
        _activationCheck.Tick += CheckForeground;
        window.SeparateRequested += separate;
        window.Deactivate += (_, _) => CheckActivation();
        window.VisibleChanged += (_, _) =>
        {
            if (window.Visible || host.Disposing || host.IsDisposed) return;
            _activationCheck.Stop();
            RestoreListOrder();
        };
        host.Disposed += (_, _) =>
        {
            Application.Idle -= WarmOnIdle;
            _activationCheck.Dispose();
        };
    }

    public bool IsOpen => _window.Visible && _window.Alongside;

    // Focus can pass through a child WebView or be temporarily unset during WM_ACTIVATE.
    // Coalesce those events before deciding that the user left both windows.
    public bool CheckActivation()
    {
        if (!IsOpen || !_host.Visible || _host.Disposing || _host.IsDisposed) return false;
        _activationCheck.Stop();
        _activationCheck.Start();
        return true;
    }

    private void CheckForeground(object? sender, EventArgs e)
    {
        _activationCheck.Stop();
        if (!IsOpen || _host.IsDisposed || !_host.Visible || _host.ContainsFocus || _window.ContainsFocus) return;
        if (!WindowActivator.IsForegroundRoot(_host.Handle) && !WindowActivator.IsForegroundRoot(_window.Handle))
            _host.Hide();
    }

    public void WarmFor(FileSearchPage page)
    {
        if (_warm || !page.Items.Any(item => !item.IsFolder && OfficePreviewDocument.IsSupported(item.FullPath))) return;
        Application.Idle -= WarmOnIdle;
        Application.Idle += WarmOnIdle;
    }

    private void WarmOnIdle(object? sender, EventArgs e)
    {
        Application.Idle -= WarmOnIdle;
        if (!_host.Visible || _host.Disposing || _host.IsDisposed) return;
        _warm = true;
        _ = _window.WarmUpAsync();
    }

    public void Show(FileSearchResult? file)
    {
        if (!_host.Visible || file is not { IsFolder: false }) { Reset(); return; }
        if (!FilePreviewPopup.CanPreviewFile(file, out var reason))
        {
            Reset();
            _status.Text = _warning = reason;
            return;
        }
        ClearWarning();
        _remember(file);
        // The wheel normally floats above other windows. Give both windows the
        // same z-order band so the user can bring either one to the front.
        if (_host.TopMost)
        {
            _restoreTopMost = true;
            _host.TopMost = false;
        }
        _window.ShowBeside(file.FullPath, _host);
    }

    private void RestoreListOrder()
    {
        if (!_restoreTopMost) return;
        _restoreTopMost = false;
        _host.TopMost = true;
    }

    private void ClearWarning()
    {
        if (_warning != null && _status.Text == _warning) _status.Text = "";
        _warning = null;
    }

    public void Reset()
    {
        _activationCheck.Stop();
        Application.Idle -= WarmOnIdle;
        ClearWarning();
        if (IsOpen)
        {
            if (_window.Pinned) _window.Detach();
            else _window.Hide();
        }
        RestoreListOrder();
    }

    public void Close()
    {
        if (IsOpen) _window.Hide();
        _host.Activate();
        _list.Focus();
    }
}
