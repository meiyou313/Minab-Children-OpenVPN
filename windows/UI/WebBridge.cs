using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using MinabOpenVPN.Core;
using MinabOpenVPN.Services;

namespace MinabOpenVPN.UI;

public sealed class WebBridge
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly AppController _app;
    private readonly Form _hostForm;
    private readonly Action<bool> _setWidgetVisible;
    private readonly Action _syncTray;
    private CoreWebView2? _webView;
    private readonly TaskCompletionSource<(bool Ok, string Detail)> _smokeTcs = new();

    public Task<(bool Ok, string Detail)> SmokeTestTask => _smokeTcs.Task;
    public bool NativeDialogVerified { get; private set; }

    public void MarkNativeDialogVerified() => NativeDialogVerified = true;

    public WebBridge(
        AppController app,
        Form hostForm,
        Action<bool> setWidgetVisible,
        Action syncTray)
    {
        _app = app;
        _hostForm = hostForm;
        _setWidgetVisible = setWidgetVisible;
        _syncTray = syncTray;

        _app.UiEvent += (eventName, payload) =>
        {
            PostMessage(new { eventName, payload });
        };
    }

    public void Attach(CoreWebView2 webView)
    {
        _webView = webView;
        _webView.WebMessageReceived += OnWebMessageReceived;
    }

    public void PostMessage(object msg)
    {
        var wv = _webView;
        if (wv == null) return;
        var json = JsonSerializer.Serialize(msg, JsonOpts);
        void Send()
        {
            try { wv.PostWebMessageAsJson(json); } catch { }
        }
        if (_hostForm.InvokeRequired)
            try { _hostForm.BeginInvoke(Send); } catch { }
        else
            Send();
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string rawJson;
        var additionalPaths = new List<string>();
        try
        {
            rawJson = e.WebMessageAsJson;
            if (e.AdditionalObjects != null)
            {
                foreach (var obj in e.AdditionalObjects)
                {
                    if (obj is CoreWebView2File fileObj && !string.IsNullOrEmpty(fileObj.Path))
                        additionalPaths.Add(fileObj.Path);
                }
            }
        }
        catch
        {
            return;
        }

        if (_hostForm.IsDisposed) return;
        try
        {
            // Yield off WebView2 COM callback before running modal file dialogs or async dispatch
            _hostForm.BeginInvoke(new Action(() => _ = HandleMessageAsync(rawJson, additionalPaths)));
        }
        catch
        {
        }
    }

    private async Task HandleMessageAsync(string rawJson, List<string> additionalPaths)
    {
        string id = string.Empty;
        string action = string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;
            id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
            action = root.TryGetProperty("action", out var actEl) ? actEl.GetString() ?? "" : "";
            var p = root.TryGetProperty("params", out var pEl) ? pEl : default;

            if (action == "smokeReady")
            {
                bool ok = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("ok", out var okEl) && okEl.GetBoolean();
                var detail = Str(p, "detail");
                _smokeTcs.TrySetResult((ok, detail));
                Reply(id, true, new { acknowledged = true }, null);
                return;
            }

            var result = await DispatchAsync(action, p, additionalPaths);
            Reply(id, true, result, null);
        }
        catch (Exception ex)
        {
            _app.Diag.Breadcrumb($"BRIDGE ERR {action}: {ex.Message}");
            Reply(id, false, null, ex.Message);
        }
    }

    private void Reply(string id, bool ok, object? result, string? error)
    {
        if (string.IsNullOrEmpty(id)) return;
        PostMessage(new { id, ok, result, error });
    }

    private Task<object?> OnUiAsync(Func<object?> func)
    {
        var tcs = new TaskCompletionSource<object?>();
        if (_hostForm.IsDisposed)
        {
            tcs.TrySetException(new ObjectDisposedException(nameof(Form)));
            return tcs.Task;
        }
        _hostForm.BeginInvoke(() =>
        {
            try { tcs.TrySetResult(func()); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        return tcs.Task;
    }

    private async Task<T> ShowDialogOnUiAsync<T>(Func<T> func)
    {
        var res = await OnUiAsync(() =>
        {
            if (_hostForm.Visible && _hostForm.WindowState != FormWindowState.Minimized)
                _hostForm.Activate();
            return func();
        });
        return res is T typed ? typed : default!;
    }

    private async Task<object?> DispatchAsync(string action, JsonElement p, List<string> additionalPaths)
    {
        switch (action)
        {
            case "getState":
                return _app.GetFullStateDto();

            case "getProfileDetail":
            {
                var prof = _app.FindProfile(Str(p, "uuid"));
                if (prof == null) throw new InvalidOperationException("Profile not found");
                return new
                {
                    uuid = prof.Uuid,
                    name = prof.Name,
                    host = prof.PrimaryRemoteHost,
                    port = prof.PrimaryRemotePort,
                    useUdp = prof.UseUdp,
                    username = prof.Username,
                    password = prof.Password,
                    groups = prof.Groups,
                    rawOvpn = prof.RawOvpn,
                    cleanExportOvpn = OvpnParser.BuildCleanExportOvpn(prof)
                };
            }

            case "connect":
            {
                var uuid = Str(p, "uuid");
                await _app.ConnectOrToggleAsync(uuid);
                return _app.GetConnectionDto();
            }

            case "disconnect":
                await _app.Vpn.DisconnectAsync(userInitiated: true);
                return _app.GetConnectionDto();

            case "connectBest":
            {
                var uuids = StrList(p, "uuids");
                await _app.ConnectBestAsync(uuids.Count > 0 ? uuids : null);
                return _app.GetConnectionDto();
            }

            case "pingLive":
            {
                var ms = await _app.RefreshLivePingAsync();
                return new { livePingMs = ms };
            }

            case "refreshPublicIp":
                await _app.RefreshPublicIpAsync();
                return _app.CurrentIpInfo;

            case "pingSingle":
            {
                var prof = _app.FindProfile(Str(p, "uuid"));
                if (prof == null) return new { ok = false };
                var res = await PingTestService.TestOneAsync(prof);
                var stale = _app.Stale;
                prof.LastPingMs = res.Status == PingStatus.Ok ? res.Ms : -1;
                prof.LastPingTime = res.TimestampMs;
                prof.LastPingResult = res.DisplayText;
                if (!string.IsNullOrEmpty(res.ResolvedIp)) prof.ResolvedIp = res.ResolvedIp;
                stale.PingUuids.Remove(prof.Uuid);
                _app.SaveAllProfilesAndMeta();
                _app.RaiseProfilesChanged();
                return new { ok = true, result = res.DisplayText, ms = prof.LastPingMs };
            }

            case "startPingTest":
            {
                var uuids = StrList(p, "uuids");
                var targets = ResolveTargets(uuids);
                _ = Task.Run(() => _app.Tester.RunPingTestAsync(_app.Profiles, targets));
                return new { started = true, count = targets.Count };
            }

            case "startRealTest":
            {
                var uuids = StrList(p, "uuids");
                var targets = ResolveTargets(uuids);
                if (!OpenVpnManager.IsAdministrator())
                    return new { started = false, adminRequired = true };
                _ = Task.Run(() => _app.Tester.RunRealTestAsync(_app.Profiles, targets));
                return new { started = true, count = targets.Count };
            }

            case "cancelTest":
                _app.Tester.CancelActiveTest();
                return new { cancelled = true };

            case "pickAndImportFiles":
            {
                bool isZip = Bool(p, "isZip");
                var group = Str(p, "group");
                bool autoDetect = Bool(p, "autoDetect", true);
                var user = Str(p, "username");
                var pass = Str(p, "password");
                bool skipIp = Bool(p, "skipIp");

                var picked = await ShowDialogOnUiAsync(() =>
                {
                    using var ofd = new OpenFileDialog
                    {
                        Multiselect = true,
                        CheckFileExists = true,
                        RestoreDirectory = true,
                        AutoUpgradeEnabled = true,
                        Title = isZip ? "Select .zip archives" : "Select .ovpn / .conf files",
                        Filter = isZip
                            ? "ZIP Archives (*.zip)|*.zip|All Files (*.*)|*.*"
                            : "OpenVPN Configs (*.ovpn;*.conf;*.zip)|*.ovpn;*.conf;*.zip|All Files (*.*)|*.*"
                    };
                    return ofd.ShowDialog(_hostForm) == DialogResult.OK ? ofd.FileNames : Array.Empty<string>();
                });

                if (picked.Length == 0) return new { cancelled = true };
                var inputs = picked.Select(f => (Path.GetFileName(f), File.ReadAllBytes(f))).ToList();
                var (imported, skipped, failed, importedUuids) = await _app.BulkImportAsync(
                    inputs, group, autoDetect, user, pass, skipIp);
                return new { cancelled = false, imported, skipped, failed, importedUuids };
            }

            case "importDroppedPaths":
            {
                if (additionalPaths.Count == 0)
                    return new { needFallback = true };

                var group = Str(p, "group");
                bool autoDetect = Bool(p, "autoDetect", true);
                var user = Str(p, "username");
                var pass = Str(p, "password");
                bool skipIp = Bool(p, "skipIp");
                var inputs = CollectDroppedInputs(additionalPaths);
                if (inputs.Count == 0)
                    return new { needFallback = false, imported = 0, skipped = 0, failed = 0, importedUuids = Array.Empty<string>() };
                var (imported, skipped, failed, importedUuids) = await _app.BulkImportAsync(
                    inputs, group, autoDetect, user, pass, skipIp);
                return new { needFallback = false, imported, skipped, failed, importedUuids };
            }

            case "importFilePaths":
            {
                var paths = StrList(p, "paths");
                var group = Str(p, "group");
                bool autoDetect = Bool(p, "autoDetect", true);
                var user = Str(p, "username");
                var pass = Str(p, "password");
                bool skipIp = Bool(p, "skipIp");
                var inputs = CollectDroppedInputs(paths);
                if (inputs.Count == 0)
                    return new { imported = 0, skipped = 0, failed = 0, importedUuids = Array.Empty<string>() };
                var (imported, skipped, failed, importedUuids) = await _app.BulkImportAsync(
                    inputs, group, autoDetect, user, pass, skipIp);
                return new { imported, skipped, failed, importedUuids };
            }

            case "takePendingExternalFiles":
            {
                var paths = (_hostForm as MainForm)?.TakePendingExternalFiles() ?? Array.Empty<string>();
                return new { paths };
            }

            case "registerOvpnAssociation":
                return new { ok = AppController.RegisterOvpnFileAssociation() };

            case "importDroppedFiles":
            {
                var group = Str(p, "group");
                bool autoDetect = Bool(p, "autoDetect", true);
                var user = Str(p, "username");
                var pass = Str(p, "password");
                bool skipIp = Bool(p, "skipIp");
                var inputs = new List<(string, byte[])>();
                if (p.TryGetProperty("files", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var f in arr.EnumerateArray())
                    {
                        var name = f.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "config.ovpn" : "config.ovpn";
                        var b64 = f.TryGetProperty("base64", out var bEl) ? bEl.GetString() ?? "" : "";
                        if (!string.IsNullOrEmpty(b64))
                            inputs.Add((name, Convert.FromBase64String(b64)));
                    }
                }
                if (inputs.Count == 0) return new { imported = 0, skipped = 0, failed = 0, importedUuids = Array.Empty<string>() };
                var (imported, skipped, failed, importedUuids) = await _app.BulkImportAsync(
                    inputs, group, autoDetect, user, pass, skipIp);
                return new { imported, skipped, failed, importedUuids };
            }

            case "importFromUrl":
            {
                var url = Str(p, "url").Trim();
                var group = Str(p, "group");
                bool autoDetect = Bool(p, "autoDetect", true);
                var user = Str(p, "username");
                var pass = Str(p, "password");
                bool skipIp = Bool(p, "skipIp");

                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("MinabOpenVPN");
                var bytes = await http.GetByteArrayAsync(url);
                var fileName = Uri.TryCreate(url, UriKind.Absolute, out var u)
                    ? Path.GetFileName(u.LocalPath)
                    : "remote.ovpn";
                if (string.IsNullOrWhiteSpace(fileName)) fileName = "remote.ovpn";
                var (imported, skipped, failed, importedUuids) = await _app.BulkImportAsync(
                    new[] { (fileName, bytes) }, group, autoDetect, user, pass, skipIp);
                return new { imported, skipped, failed, importedUuids };
            }

            case "pickBackupInspect":
            {
                var path = await ShowDialogOnUiAsync(() =>
                {
                    using var ofd = new OpenFileDialog
                    {
                        CheckFileExists = true,
                        RestoreDirectory = true,
                        AutoUpgradeEnabled = true,
                        Title = "Select Minab Backup ZIP",
                        Filter = "Minab Backup ZIP (*.zip)|*.zip|All Files (*.*)|*.*"
                    };
                    return ofd.ShowDialog(_hostForm) == DialogResult.OK ? ofd.FileName : "";
                });
                if (string.IsNullOrEmpty(path)) return new { cancelled = true };
                var bytes = File.ReadAllBytes(path);
                var preview = BackupService.InspectBackup(bytes);
                return new { cancelled = false, path, preview };
            }

            case "restoreBackup":
            {
                var path = Str(p, "path");
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                    return new { ok = false, error = "File not found" };
                var bytes = File.ReadAllBytes(path);
                var res = BackupService.RestoreBackup(
                    bytes, _app.Profiles, _app.Categories, _app.Favorites, _app.Settings);
                _app.SaveAllProfilesAndMeta();
                return new { ok = string.IsNullOrEmpty(res.Error), result = res };
            }

            case "saveBackup":
            {
                var scopeType = Str(p, "scopeType", BackupService.ScopeAll);
                var scopeLabel = Str(p, "scopeLabel", "All");
                var uuids = StrList(p, "uuids");
                var targets = scopeType == BackupService.ScopeAll
                    ? _app.GetProfilesCopy()
                    : ResolveTargets(uuids);
                if (targets.Count == 0) return new { saved = false, error = "No servers in scope" };
                bool isShare = Bool(p, "isShare");
                var suggested = isShare
                    ? BackupService.BuildShareZipFileName(scopeType, scopeLabel, targets.Count)
                    : BackupService.BuildBackupFileName(scopeType, scopeLabel, targets.Count);

                var dest = await ShowDialogOnUiAsync(() =>
                {
                    using var sfd = new SaveFileDialog
                    {
                        RestoreDirectory = true,
                        AutoUpgradeEnabled = true,
                        FileName = suggested,
                        Filter = "ZIP Archive (*.zip)|*.zip",
                        DefaultExt = "zip"
                    };
                    return sfd.ShowDialog(_hostForm) == DialogResult.OK ? sfd.FileName : "";
                });

                if (string.IsNullOrEmpty(dest)) return new { cancelled = true };
                using (var fs = File.Create(dest))
                {
                    if (isShare)
                        BackupService.WriteShareZip(fs, targets, scopeType, scopeLabel);
                    else
                        BackupService.WriteFullBackupZip(fs, targets, scopeType, scopeLabel, _app.Categories, _app.Favorites, _app.Settings);
                }
                return new { saved = true, path = dest, count = targets.Count };
            }

            case "exportSingleOvpn":
            {
                var prof = _app.FindProfile(Str(p, "uuid"));
                if (prof == null) return new { saved = false };
                var suggested = BackupService.BuildSingleOvpnFileName(prof);
                var dest = await ShowDialogOnUiAsync(() =>
                {
                    using var sfd = new SaveFileDialog
                    {
                        RestoreDirectory = true,
                        AutoUpgradeEnabled = true,
                        FileName = suggested,
                        Filter = "OpenVPN Profile (*.ovpn)|*.ovpn",
                        DefaultExt = "ovpn"
                    };
                    return sfd.ShowDialog(_hostForm) == DialogResult.OK ? sfd.FileName : "";
                });
                if (string.IsNullOrEmpty(dest)) return new { cancelled = true };
                File.WriteAllText(dest, OvpnParser.BuildCleanExportOvpn(prof), Encoding.UTF8);
                return new { saved = true, path = dest };
            }

            case "setCredentials":
            {
                var uuids = StrList(p, "uuids");
                var user = Str(p, "username");
                var pass = Str(p, "password");
                bool saveDefault = Bool(p, "saveDefault");
                var targets = uuids.Count > 0 ? ResolveTargets(uuids) : _app.GetProfilesCopy();
                foreach (var t in targets)
                {
                    t.Username = user;
                    t.Password = pass;
                }
                if (saveDefault)
                    _app.Storage.SaveSharedCredentials(user, pass);
                _app.SaveAllProfilesAndMeta();
                return new { updated = targets.Count };
            }

            case "toggleFavorite":
            {
                var uuid = Str(p, "uuid");
                if (!_app.Favorites.Add(uuid))
                    _app.Favorites.Remove(uuid);
                _app.SaveAllProfilesAndMeta();
                return new { isFavorite = _app.Favorites.Contains(uuid) };
            }

            case "setFavoritesBulk":
            {
                var uuids = StrList(p, "uuids");
                bool fav = !p.TryGetProperty("favorite", out var fe) || fe.GetBoolean();
                foreach (var u in uuids)
                {
                    if (string.IsNullOrWhiteSpace(u)) continue;
                    if (fav) _app.Favorites.Add(u);
                    else _app.Favorites.Remove(u);
                }
                _app.SaveAllProfilesAndMeta();
                return new { updated = uuids.Count };
            }

            case "renameProfile":
            {
                var prof = _app.FindProfile(Str(p, "uuid"));
                var newName = Str(p, "name").Trim();
                if (prof != null && !string.IsNullOrEmpty(newName))
                {
                    prof.Name = newName;
                    _app.SaveAllProfilesAndMeta();
                }
                return new { ok = prof != null };
            }

            case "updateProfileDetails":
            {
                var prof = _app.FindProfile(Str(p, "uuid"));
                if (prof == null) return new { ok = false };
                var newName = Str(p, "name").Trim();
                var rawOvpn = p.TryGetProperty("rawOvpn", out var ro) ? ro.GetString() : null;
                if (!string.IsNullOrEmpty(rawOvpn))
                {
                    var reparsed = OvpnParser.ParseOvpn(rawOvpn, string.IsNullOrEmpty(newName) ? prof.Name : newName);
                    prof.RawOvpn = reparsed.RawOvpn;
                    prof.PrimaryRemoteHost = reparsed.PrimaryRemoteHost;
                    prof.PrimaryRemotePort = reparsed.PrimaryRemotePort;
                    prof.UseUdp = reparsed.UseUdp;
                    prof.RequiresAuth = reparsed.RequiresAuth;
                }
                if (!string.IsNullOrEmpty(newName)) prof.Name = newName;
                if (p.TryGetProperty("username", out var ue)) prof.Username = ue.GetString() ?? "";
                if (p.TryGetProperty("password", out var pe)) prof.Password = pe.GetString() ?? "";
                _app.SaveAllProfilesAndMeta();
                return new { ok = true };
            }

            case "deleteProfiles":
            {
                var uuids = new HashSet<string>(StrList(p, "uuids"), StringComparer.OrdinalIgnoreCase);
                var fromGroup = p.TryGetProperty("fromGroup", out var fg) ? fg.GetString() : null;
                if (!string.IsNullOrEmpty(fromGroup) &&
                    !fromGroup.Equals("__all__", StringComparison.OrdinalIgnoreCase) &&
                    !fromGroup.Equals("__favorites__", StringComparison.OrdinalIgnoreCase) &&
                    !fromGroup.Equals("__active__", StringComparison.OrdinalIgnoreCase) &&
                    !fromGroup.Equals("__inactive__", StringComparison.OrdinalIgnoreCase))
                {
                    int removed = 0;
                    foreach (var prof in _app.Profiles.Where(x => uuids.Contains(x.Uuid)))
                    {
                        ProfileLogicService.RemoveGroupFromProfile(prof, fromGroup);
                        removed++;
                    }
                    _app.SaveAllProfilesAndMeta();
                    return new { mode = "group", count = removed };
                }

                if (uuids.Contains(_app.Vpn.ActiveProfileUuid))
                    await _app.Vpn.DisconnectAsync(userInitiated: true);
                int del = _app.Profiles.RemoveAll(x => uuids.Contains(x.Uuid));
                foreach (var u in uuids)
                {
                    _app.Favorites.Remove(u);
                    _app.Stale.PingUuids.Remove(u);
                    _app.Stale.RealUuids.Remove(u);
                }
                var stats = _app.Storage.LoadServerStats();
                foreach (var u in uuids) stats.Remove(u);
                _app.Storage.SaveServerStats(stats);
                _app.SaveAllProfilesAndMeta();
                return new { mode = "permanent", count = del };
            }

            case "addToGroup":
            case "moveToGroup":
            {
                var uuids = StrList(p, "uuids");
                var group = ProfileLogicService.NormaliseCategory(Str(p, "group"));
                bool move = action == "moveToGroup";
                bool brandNew = !_app.Categories.Categories.Contains(group, StringComparer.OrdinalIgnoreCase) &&
                                !_app.Profiles.Any(x => x.Groups.Contains(group, StringComparer.OrdinalIgnoreCase));
                if (!_app.Categories.Categories.Contains(group, StringComparer.OrdinalIgnoreCase))
                    _app.Categories.Categories.Add(group);
                if (!group.Equals(AppConstants.DefaultCategory, StringComparison.OrdinalIgnoreCase) &&
                    !_app.Categories.ManualCategories.Contains(group, StringComparer.OrdinalIgnoreCase))
                {
                    _app.Categories.ManualCategories.Add(group);
                }
                if (brandNew) _app.StampNewManualGroup(group);
                foreach (var t in ResolveTargets(uuids))
                {
                    if (move) ProfileLogicService.SetProfileSingleGroup(t, group);
                    else ProfileLogicService.AddGroupToProfile(t, group);
                }
                _app.SaveAllProfilesAndMeta();
                return new { ok = true, group };
            }

            case "setProfileGroups":
            {
                var prof = _app.FindProfile(Str(p, "uuid"));
                var groups = StrList(p, "groups");
                if (prof != null)
                {
                    prof.Groups = groups.Count > 0 ? groups : new List<string> { AppConstants.DefaultCategory };
                    foreach (var g in prof.Groups)
                    {
                        if (!g.Equals(AppConstants.DefaultCategory, StringComparison.OrdinalIgnoreCase) &&
                            !_app.Categories.Categories.Contains(g, StringComparer.OrdinalIgnoreCase))
                        {
                            _app.Categories.Categories.Add(g);
                            _app.Categories.ManualCategories.Add(g);
                            _app.StampNewManualGroup(g);
                        }
                    }
                    _app.SaveAllProfilesAndMeta();
                }
                return new { ok = prof != null };
            }

            case "createCategory":
            {
                var name = Str(p, "name").Trim();
                if (!string.IsNullOrEmpty(name))
                {
                    bool brandNew = !_app.Categories.Categories.Contains(name, StringComparer.OrdinalIgnoreCase) &&
                                    !_app.Profiles.Any(x => x.Groups.Contains(name, StringComparer.OrdinalIgnoreCase));
                    if (!_app.Categories.Categories.Contains(name, StringComparer.OrdinalIgnoreCase))
                        _app.Categories.Categories.Add(name);
                    if (!_app.Categories.ManualCategories.Contains(name, StringComparer.OrdinalIgnoreCase))
                        _app.Categories.ManualCategories.Add(name);
                    if (brandNew) _app.StampNewManualGroup(name);
                    _app.SaveAllProfilesAndMeta();
                }
                return new { ok = !string.IsNullOrEmpty(name) };
            }

            case "markGroupSeen":
                _app.MarkGroupSeen(Str(p, "name"));
                return new { ok = true };

            case "markProfileSeen":
                _app.MarkProfileSeen(Str(p, "uuid"));
                return new { ok = true };

            case "renameCategory":
            {
                var oldName = Str(p, "oldName");
                var newName = Str(p, "newName").Trim();
                if (!string.IsNullOrEmpty(oldName) && !string.IsNullOrEmpty(newName))
                {
                    ReplaceCategoryName(_app.Categories.Categories, oldName, newName);
                    ReplaceCategoryName(_app.Categories.ManualCategories, oldName, newName);
                    ReplaceCategoryName(_app.Categories.CustomOrder, oldName, newName);
                    foreach (var prof in _app.Profiles)
                    {
                        for (int i = 0; i < prof.Groups.Count; i++)
                        {
                            if (prof.Groups[i].Equals(oldName, StringComparison.OrdinalIgnoreCase))
                                prof.Groups[i] = newName;
                        }
                        prof.Groups = prof.Groups.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    }
                    _app.SaveAllProfilesAndMeta();
                }
                return new { ok = true };
            }

            case "deleteCategory":
            {
                var name = Str(p, "name");
                _app.Categories.Categories.RemoveAll(c => c.Equals(name, StringComparison.OrdinalIgnoreCase));
                _app.Categories.ManualCategories.RemoveAll(c => c.Equals(name, StringComparison.OrdinalIgnoreCase));
                _app.Categories.CustomOrder.RemoveAll(c => c.Equals(name, StringComparison.OrdinalIgnoreCase));
                foreach (var prof in _app.Profiles)
                    ProfileLogicService.RemoveGroupFromProfile(prof, name);
                _app.SaveAllProfilesAndMeta();
                return new { ok = true };
            }

            case "reorderCategories":
            {
                _app.Categories.CustomOrder = StrList(p, "order");
                _app.SaveAllProfilesAndMeta();
                return new { ok = true };
            }

            case "cleanEmptyGroups":
            {
                bool includeManual = Bool(p, "includeManual");
                var (emptyAuto, emptyManual) = ProfileLogicService.GetEmptyCategories(_app.Categories, _app.Profiles);
                var toRemove = new List<string>(emptyAuto);
                if (includeManual) toRemove.AddRange(emptyManual);
                foreach (var g in toRemove)
                {
                    _app.Categories.Categories.RemoveAll(x => x.Equals(g, StringComparison.OrdinalIgnoreCase));
                    _app.Categories.ManualCategories.RemoveAll(x => x.Equals(g, StringComparison.OrdinalIgnoreCase));
                    _app.Categories.CustomOrder.RemoveAll(x => x.Equals(g, StringComparison.OrdinalIgnoreCase));
                }
                _app.SaveAllProfilesAndMeta();
                return new { removed = toRemove.Count };
            }

            case "smartDeduplicate":
            {
                var stats = _app.Storage.LoadServerStats();
                int removed = ProfileLogicService.ExecuteSmartDeduplication(
                    _app.Profiles, _app.Favorites, _app.Categories, _app.Stale, stats, _app.Vpn.ActiveProfileUuid);
                _app.Storage.SaveServerStats(stats);
                _app.SaveAllProfilesAndMeta();
                return new { removed };
            }

            case "getDeadServers":
            {
                int minFails = Int(p, "minFails", 2);
                int minNets = Int(p, "minNetworks", 1);
                var stats = _app.Storage.LoadServerStats();
                var dead = ProfileLogicService.FindDeadServers(
                    _app.Profiles, stats, _app.Vpn.ActiveProfileUuid, minFails, minNets);
                return dead.Select(x => new
                {
                    uuid = x.Profile.Uuid,
                    name = x.Profile.Name,
                    groups = x.Profile.GetGroupsDisplayText(),
                    flag = CountryCodes.FlagCodeForProfile(x.Profile),
                    totalTests = x.Stat.TotalTests,
                    networkCount = x.Stat.FailedNetworks.Count
                }).ToList();
            }

            case "deleteFailedServers":
            {
                bool includeUntested = Bool(p, "includeUntested");
                var toDel = _app.Profiles.Where(x =>
                    x.Uuid != _app.Vpn.ActiveProfileUuid &&
                    (ProfileLogicService.IsFailed(x) || (includeUntested && !ProfileLogicService.IsTested(x))))
                    .Select(x => x.Uuid)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                int deleted = _app.Profiles.RemoveAll(x => toDel.Contains(x.Uuid));
                foreach (var u in toDel)
                {
                    _app.Favorites.Remove(u);
                    _app.Stale.PingUuids.Remove(u);
                    _app.Stale.RealUuids.Remove(u);
                }
                _app.SaveAllProfilesAndMeta();
                return new { deleted };
            }

            case "redetectIp":
            {
                var targets = ResolveTargets(StrList(p, "uuids"));
                _ = Task.Run(() => _app.RedetectCountriesAsync(targets, forceRefresh: true, assignGroups: true));
                return new { started = true, count = targets.Count };
            }

            case "cancelRedetectIp":
                _app.CancelRedetectIp();
                return new { cancelled = true };

            case "getTestHistory":
                return _app.Storage.LoadTestHistory();

            case "renameHistoryNetwork":
            {
                var fp = Str(p, "fingerprint");
                var label = Str(p, "label").Trim();
                var labels = _app.Storage.LoadNetworkLabels();
                if (!string.IsNullOrEmpty(fp))
                {
                    if (string.IsNullOrEmpty(label)) labels.Remove(fp);
                    else labels[fp] = label;
                    _app.Storage.SaveNetworkLabels(labels);
                    var runs = _app.Storage.LoadTestHistory();
                    foreach (var r in runs.Where(r => r.NetworkFingerprint == fp))
                        r.NetworkLabel = string.IsNullOrEmpty(label) ? fp : label;
                    _app.Storage.SaveTestHistory(runs);
                }
                return new { ok = true };
            }

            case "applyHistoryRun":
            {
                var id = Str(p, "runId");
                var run = _app.Storage.LoadTestHistory().FirstOrDefault(r => r.Id == id);
                if (run == null) return new { applied = 0 };
                int applied = _app.History.ApplyRunToProfiles(run, _app.Profiles, _app.Stale);
                _app.SaveAllProfilesAndMeta();
                return new { applied };
            }

            case "deleteHistoryRun":
            {
                var id = Str(p, "runId");
                var runs = _app.Storage.LoadTestHistory();
                runs.RemoveAll(r => r.Id == id);
                _app.Storage.SaveTestHistory(runs);
                return new { ok = true };
            }

            case "getGraphData":
            {
                var period = Str(p, "period", "daily");
                var buckets = period switch
                {
                    "weekly" => _app.Storage.GetWeeklyUsageBuckets(),
                    "monthly" => _app.Storage.GetMonthlyUsageBuckets(),
                    _ => _app.Storage.GetDailyUsageBuckets()
                };
                var (m1, m5, hr) = _app.Vpn.GetTrafficSeries();
                return new { period, buckets, totalBytes = buckets.Sum(b => b.Bytes), min1 = m1, min5 = m5, hour = hr };
            }

            case "updateSettings":
            {
                var prevMode = _app.Settings.PerAppMode;
                var prevPaths = string.Join("|", _app.Settings.PerAppPaths);
                var prevDns = _app.Settings.PerAppRouteDns;
                ApplySettingsPatch(p);
                _app.SaveAllProfilesAndMeta();
                _syncTray();

                bool reconnectRequired = false;
                if (_app.Vpn.State == VpnConnectState.Connected && !_app.Tester.IsRunning)
                {
                    bool modeChanged = !string.Equals(prevMode, _app.Settings.PerAppMode, StringComparison.OrdinalIgnoreCase);
                    bool pathsChanged = !string.Equals(prevPaths, string.Join("|", _app.Settings.PerAppPaths), StringComparison.OrdinalIgnoreCase);
                    bool dnsChanged = prevDns != _app.Settings.PerAppRouteDns;

                    if (modeChanged || pathsChanged || dnsChanged)
                    {
                        bool involvedInclude = prevMode == "include" || _app.Settings.PerAppMode == "include";
                        if (modeChanged && involvedInclude)
                        {
                            reconnectRequired = true;
                        }
                        else if (_app.Settings.PerAppMode is "include" or "exclude" && _app.Settings.PerAppPaths.Count > 0)
                        {
                            _app.SplitTunnel.Start(
                                _app.Settings.PerAppMode,
                                _app.Settings.PerAppPaths,
                                _app.Settings.PerAppRouteDns,
                                _app.Vpn.AssignedTunnelIp,
                                _app.Vpn.ActiveOpenVpnPid,
                                _app.Vpn.ActiveRemoteHost);
                            _app.NotifyConnectionChanged();
                        }
                        else
                        {
                            _app.SplitTunnel.Stop();
                            _app.NotifyConnectionChanged();
                        }
                    }
                }
                return new
                {
                    settings = _app.Settings,
                    reconnectRequired,
                    splitTunnel = new
                    {
                        active = _app.SplitTunnel.IsActive,
                        mode = _app.SplitTunnel.ActiveMode,
                        appCount = _app.SplitTunnel.ActiveAppCount,
                        tcpCount = _app.SplitTunnel.RoutedTcpCount,
                        udpCount = _app.SplitTunnel.RoutedUdpCount,
                        error = _app.SplitTunnel.LastError
                    }
                };
            }

            case "checkUpdates":
                return await _app.Updater.CheckForUpdatesAsync(Bool(p, "force"));

            case "cancelUpdateCheck":
                _app.Updater.CancelActiveCheck();
                return new { cancelled = true };

            case "openExternalUrl":
            {
                var url = Str(p, "url");
                if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                    url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                {
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                }
                return new { ok = true };
            }

            case "getDiagnostics":
                return new
                {
                    overview = _app.Diag.GetSystemOverview(_app.Profiles.Count, _app.Vpn.GetOpenVpnVersionLabel()),
                    crashes = _app.Diag.GetCrashText(),
                    appLog = _app.Diag.GetBreadcrumbsText(),
                    ovpnLog = _app.Diag.GetOpenVpnLogText()
                };

            case "saveDiagnosticsTxt":
            {
                var fname = $"Minab-DebugLog_v{AppConstants.VersionName}_{BackupService.FormatTimestampForFile(DateTime.Now)}.txt";
                var dest = await ShowDialogOnUiAsync(() =>
                {
                    using var sfd = new SaveFileDialog
                    {
                        RestoreDirectory = true,
                        AutoUpgradeEnabled = true,
                        FileName = fname,
                        Filter = "Text Log (*.txt)|*.txt",
                        DefaultExt = "txt"
                    };
                    return sfd.ShowDialog(_hostForm) == DialogResult.OK ? sfd.FileName : "";
                });
                if (string.IsNullOrEmpty(dest)) return new { cancelled = true };
                var content = _app.Diag.BuildFullReport(_app.Profiles.Count, _app.Vpn.GetOpenVpnVersionLabel());
                File.WriteAllText(dest, content, Encoding.UTF8);
                return new { saved = true, path = dest };
            }

            case "copyText":
            {
                var text = Str(p, "text");
                await OnUiAsync(() => { Clipboard.SetText(text ?? ""); return null; });
                return new { ok = true };
            }

            case "clearDiagnostics":
                _app.Diag.ClearAllLogs();
                return new { ok = true };

            case "setLogStreamActive":
                _app.IsLogStreamActive = Bool(p, "active");
                return new { ok = true };

            case "getSavedSharedCreds":
            {
                var (u, pw) = _app.Storage.LoadSharedCredentials();
                return new { username = u, password = pw };
            }

            case "logClientError":
            {
                var msg = Str(p, "message");
                if (!string.IsNullOrWhiteSpace(msg))
                    _app.Diag.Breadcrumb("UI ERR: " + msg);
                return new { ok = true };
            }

            case "runOpenSslSpeed":
                return new { output = await _app.Vpn.RunOpenSslSpeedAsync() };

            case "restartAsAdmin":
            {
                var pending = Str(p, "pendingArg");
                bool started = OpenVpnManager.RestartElevated(pending);
                if (started)
                {
                    await _hostForm.InvokeAsyncIfNeeded(() =>
                    {
                        if (_hostForm is MainForm mf) mf.RequestExit();
                        else Application.Exit();
                    });
                }
                return new { started };
            }

            case "createDesktopShortcut":
                return new { created = AppController.CreateDesktopShortcut() };

            case "openDataFolder":
                Process.Start(new ProcessStartInfo(_app.Storage.DataDir) { UseShellExecute = true });
                return new { ok = true };

            case "browseOpenVpnExe":
            {
                var chosen = await ShowDialogOnUiAsync(() =>
                {
                    using var ofd = new OpenFileDialog
                    {
                        CheckFileExists = true,
                        RestoreDirectory = true,
                        AutoUpgradeEnabled = true,
                        Title = "Select openvpn.exe",
                        Filter = "openvpn.exe|openvpn.exe|Executable (*.exe)|*.exe"
                    };
                    return ofd.ShowDialog(_hostForm) == DialogResult.OK ? ofd.FileName : "";
                });
                if (!string.IsNullOrEmpty(chosen))
                {
                    _app.Settings.CustomOpenVpnPath = chosen;
                    _app.SaveAllProfilesAndMeta();
                }
                return new { path = _app.Settings.CustomOpenVpnPath };
            }

            case "pickExeFile":
            {
                var paths = await ShowDialogOnUiAsync(() =>
                {
                    using var ofd = new OpenFileDialog
                    {
                        CheckFileExists = true,
                        Multiselect = true,
                        RestoreDirectory = true,
                        AutoUpgradeEnabled = true,
                        Title = "Select application (.exe)",
                        Filter = "Applications (*.exe)|*.exe"
                    };
                    return ofd.ShowDialog(_hostForm) == DialogResult.OK ? ofd.FileNames : Array.Empty<string>();
                });
                return new { cancelled = paths.Length == 0, paths };
            }

            case "listRunningApps":
            {
                var list = await Task.Run(() =>
                {
                    var map = new Dictionary<string, (string Name, string Title, string Path)>(StringComparer.OrdinalIgnoreCase);
                    int selfPid = Environment.ProcessId;
                    foreach (var proc in Process.GetProcesses())
                    {
                        try
                        {
                            if (proc.Id <= 4 || proc.Id == selfPid) continue;
                            var pname = proc.ProcessName ?? "";
                            if (pname.Equals("openvpn", StringComparison.OrdinalIgnoreCase) ||
                                pname.Equals("svchost", StringComparison.OrdinalIgnoreCase) ||
                                pname.Equals("conhost", StringComparison.OrdinalIgnoreCase))
                                continue;

                            string? path = null;
                            try { path = proc.MainModule?.FileName; } catch { }
                            if (string.IsNullOrWhiteSpace(path)) continue;
                            path = WinDivertSplitTunnelService.NormalizeExePath(path);

                            string title = "";
                            try { title = proc.MainWindowTitle?.Trim() ?? ""; } catch { }

                            var fileName = Path.GetFileName(path);
                            if (map.TryGetValue(path, out var existing))
                            {
                                if (string.IsNullOrEmpty(existing.Title) && !string.IsNullOrEmpty(title))
                                    map[path] = (fileName, title, path);
                            }
                            else
                            {
                                map[path] = (fileName, title, path);
                            }
                        }
                        catch { }
                        finally
                        {
                            try { proc.Dispose(); } catch { }
                        }
                    }

                    return map.Values
                        .OrderByDescending(a => !string.IsNullOrEmpty(a.Title))
                        .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                        .Select(a => new { name = a.Name, title = a.Title, path = a.Path })
                        .ToList();
                });
                return new { apps = list };
            }

            default:
                throw new InvalidOperationException($"Unknown action: {action}");
        }
    }

    private static List<(string FileName, byte[] Bytes)> CollectDroppedInputs(IEnumerable<string> paths)
    {
        const int maxFiles = 500;
        var inputs = new List<(string FileName, byte[] Bytes)>();
        foreach (var path in paths)
        {
            if (inputs.Count >= maxFiles) break;
            try
            {
                if (File.Exists(path))
                {
                    inputs.Add((Path.GetFileName(path), File.ReadAllBytes(path)));
                }
                else if (Directory.Exists(path))
                {
                    foreach (var f in Directory.EnumerateFiles(path, "*.*", SearchOption.AllDirectories))
                    {
                        if (inputs.Count >= maxFiles) break;
                        var ext = Path.GetExtension(f);
                        if (ext.Equals(".ovpn", StringComparison.OrdinalIgnoreCase) ||
                            ext.Equals(".conf", StringComparison.OrdinalIgnoreCase) ||
                            ext.Equals(".zip", StringComparison.OrdinalIgnoreCase))
                        {
                            inputs.Add((Path.GetFileName(f), File.ReadAllBytes(f)));
                        }
                    }
                }
            }
            catch
            {
            }
        }
        return inputs;
    }

    private List<VpnProfile> ResolveTargets(List<string> uuids)
    {
        if (uuids.Count == 0) return _app.GetProfilesCopy();
        var set = new HashSet<string>(uuids, StringComparer.OrdinalIgnoreCase);
        return _app.GetProfilesCopy().Where(p => set.Contains(p.Uuid)).ToList();
    }

    private void ApplySettingsPatch(JsonElement p)
    {
        var s = _app.Settings;
        if (p.TryGetProperty("themeMode", out var tm)) s.ThemeMode = tm.GetInt32();
        if (p.TryGetProperty("language", out var lg)) s.Language = lg.GetString() ?? "system";
        if (p.TryGetProperty("sortMode", out var sm)) s.SortMode = sm.GetInt32();
        if (p.TryGetProperty("autoFailover", out var af)) s.AutoFailover = af.GetBoolean();
        if (p.TryGetProperty("netChangeReconnect", out var nc)) s.NetChangeReconnect = nc.GetBoolean();
        if (p.TryGetProperty("showSpeedNotification", out var ss)) s.ShowSpeedNotification = ss.GetBoolean();
        if (p.TryGetProperty("showConnectionPopup", out var scp)) s.ShowConnectionPopup = scp.GetBoolean();
        if (p.TryGetProperty("playConnectionSound", out var pcs))
        {
            bool nextSound = pcs.GetBoolean();
            bool turnedOn = !s.PlayConnectionSound && nextSound;
            s.PlayConnectionSound = nextSound;
            if (turnedOn) ConnectionSoundPlayer.Play(true);
        }
        if (p.TryGetProperty("defaultVpnUuid", out var dv)) s.DefaultVpnUuid = dv.GetString() ?? "";
        if (p.TryGetProperty("keepVpnConnected", out var kv)) s.KeepVpnConnected = kv.GetBoolean();
        if (p.TryGetProperty("encryptProfiles", out var ep)) s.EncryptProfiles = ep.GetBoolean();
        if (p.TryGetProperty("useSystemProxy", out var sp)) s.UseSystemProxy = sp.GetBoolean();
        if (p.TryGetProperty("screenOffPause", out var sop)) s.ScreenOffPause = sop.GetBoolean();
        if (p.TryGetProperty("showLogWindow", out var slw)) s.ShowLogWindow = slw.GetBoolean();
        if (p.TryGetProperty("customOpenVpnPath", out var cop)) s.CustomOpenVpnPath = cop.GetString() ?? "";
        if (p.TryGetProperty("minimizeToTray", out var mtt)) s.MinimizeToTray = mtt.GetBoolean();
        if (p.TryGetProperty("wrapGroupChips", out var wgc)) s.WrapGroupChips = wgc.GetBoolean();
        if (p.TryGetProperty("perAppMode", out var pam))
        {
            var m = (pam.GetString() ?? "off").Trim().ToLowerInvariant();
            s.PerAppMode = m is "include" or "exclude" ? m : "off";
        }
        if (p.TryGetProperty("perAppPaths", out var pap) && pap.ValueKind == JsonValueKind.Array)
        {
            s.PerAppPaths = pap.EnumerateArray()
                .Select(x => WinDivertSplitTunnelService.NormalizeExePath(x.GetString()))
                .Where(x => !string.IsNullOrEmpty(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        if (p.TryGetProperty("perAppRouteDns", out var prd)) s.PerAppRouteDns = prd.GetBoolean();
        if (p.TryGetProperty("startWithWindows", out var sww))
        {
            s.StartWithWindows = sww.GetBoolean();
            AppController.ApplyStartWithWindows(s.StartWithWindows);
        }
        if (p.TryGetProperty("floatingWidgetEnabled", out var fwe))
        {
            s.FloatingWidgetEnabled = fwe.GetBoolean();
            _hostForm.BeginInvoke(() => _setWidgetVisible(s.FloatingWidgetEnabled));
        }
        if (p.TryGetProperty("bypassRoutes", out var br) && br.ValueKind == JsonValueKind.Array)
        {
            s.BypassRoutes = br.EnumerateArray()
                .Select(x => x.GetString()?.Trim() ?? "")
                .Where(x => !string.IsNullOrEmpty(x))
                .ToList();
        }
        if (p.TryGetProperty("realTestWaitSeconds", out var rtw))
            s.RealTestWaitSeconds = Math.Clamp(rtw.GetInt32(), RealTestSettingsDefaults.MinWaitSeconds, RealTestSettingsDefaults.MaxWaitSeconds);
        if (p.TryGetProperty("realTestMaxServers", out var rtm))
        {
            var val = rtm.GetInt32();
            s.RealTestMaxServers = val <= RealTestSettingsDefaults.AllServers
                ? RealTestSettingsDefaults.RecommendedMaxServers
                : Math.Clamp(val, RealTestSettingsDefaults.MinMaxServers, RealTestSettingsDefaults.MaxMaxServers);
        }
        if (p.TryGetProperty("realTestUnpinged", out var rtu))
            s.RealTestUnpinged = rtu.GetBoolean();
        if (p.TryGetProperty("realTestUrl", out var rtuUrl))
            s.RealTestUrl = rtuUrl.GetString() ?? RealTestSettingsDefaults.RecommendedTestUrl;
    }

    private static void ReplaceCategoryName(List<string> list, string oldName, string newName)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Equals(oldName, StringComparison.OrdinalIgnoreCase))
                list[i] = newName;
        }
        var dedup = list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        list.Clear();
        list.AddRange(dedup);
    }

    private static string Str(JsonElement obj, string prop, string def = "") =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString() ?? def
            : def;

    private static bool Bool(JsonElement obj, string prop, bool def = false) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(prop, out var el) &&
        (el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False)
            ? el.GetBoolean()
            : def;

    private static int Int(JsonElement obj, string prop, int def = 0) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(prop, out var el) && el.TryGetInt32(out var v)
            ? v
            : def;

    private static List<string> StrList(JsonElement obj, string prop)
    {
        var outList = new List<string>();
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(prop, out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in arr.EnumerateArray())
                if (el.GetString() is string s && !string.IsNullOrEmpty(s)) outList.Add(s);
        }
        return outList;
    }
}

internal static class FormExtensions
{
    public static Task InvokeAsyncIfNeeded(this Form form, Action action)
    {
        if (!form.InvokeRequired) { action(); return Task.CompletedTask; }
        var tcs = new TaskCompletionSource();
        form.BeginInvoke(() => { action(); tcs.SetResult(); });
        return tcs.Task;
    }
}
