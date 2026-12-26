using System;
using System.Threading;
using System.Threading.Tasks;
using BetterJoy.Localization;
using Tmds.DBus.Protocol;

namespace BetterJoy.App.Adwaita;

/// <summary>
/// Lightweight FreeDesktop StatusNotifierItem + com.canonical.dbusmenu implementation
/// over <see cref="Tmds.DBus.Protocol"/> for the native GTK4/Libadwaita frontend.
/// Advertises the theme-aware monochrome <c>betterjoy-symbolic</c> vector icon and
/// disposes cleanly without triggering <see cref="TaskCanceledException"/>.
/// </summary>
internal sealed class LinuxStatusNotifierTray : IDisposable
{
    private const string SniObjectPath = "/StatusNotifierItem";
    private const string MenuObjectPath = "/MenuBar";
    private const string SniInterface = "org.kde.StatusNotifierItem";
    private const string MenuInterface = "com.canonical.dbusmenu";
    private const string PropertiesInterface = "org.freedesktop.DBus.Properties";
    private const string WatcherService = "org.kde.StatusNotifierWatcher";
    private const string WatcherPath = "/StatusNotifierWatcher";
    private const string WatcherInterface = "org.kde.StatusNotifierWatcher";
    private const string DBusService = "org.freedesktop.DBus";
    private const string DBusPath = "/org/freedesktop/DBus";
    private const string DBusInterface = "org.freedesktop.DBus";

    private readonly Action _onShow;
    private readonly Action _onPair;
    private readonly Action _onQuit;
    private readonly string _iconName;
    private readonly string _iconThemePath;

    private Connection? _conn;
    private CancellationTokenSource? _cts;
    private volatile bool _disposed;
    private uint _menuRevision = 1;
    private readonly Action _langChangedHandler;

    public LinuxStatusNotifierTray(Action onShow, Action onPair, Action onQuit, string iconName = "betterjoy-symbolic")
    {
        _onShow = onShow;
        _onPair = onPair;
        _onQuit = onQuit;
        _iconName = iconName;
        _iconThemePath = LinuxTrayIconHelper.ResolveIconThemePath(iconName) ?? string.Empty;
        _langChangedHandler = () => { _menuRevision++; };
        L.LanguageChanged += _langChangedHandler;
    }

    public void Start()
    {
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _ = Task.Run(() => StartAsync(ct), ct);
    }

    private async Task StartAsync(CancellationToken ct)
    {
        try
        {
            var address = Address.Session;
            if (string.IsNullOrEmpty(address))
            {
                return;
            }

            var conn = new Connection(address);
            await conn.ConnectAsync().ConfigureAwait(false);
            if (_disposed || ct.IsCancellationRequested)
            {
                conn.Dispose();
                return;
            }

            _conn = conn;
            conn.AddMethodHandler(new SniMethodHandler(this));
            conn.AddMethodHandler(new DbusMenuMethodHandler(this));

            var serviceName = $"org.kde.StatusNotifierItem-{Environment.ProcessId}-1";
            try
            {
                var reqMsg = BuildRequestNameMessage(conn, serviceName);
                await conn.CallMethodAsync(reqMsg).ConfigureAwait(false);
            }
            catch
            {
                serviceName = conn.UniqueName ?? serviceName;
            }

            var regMsg = BuildRegisterMessage(conn, serviceName);
            await conn.CallMethodAsync(regMsg).ConfigureAwait(false);
        }
        catch
        {
            // Tray icon is optional on minimal compositors without StatusNotifierWatcher.
        }
    }

    private static MessageBuffer BuildRequestNameMessage(Connection conn, string serviceName)
    {
        using var writer = conn.GetMessageWriter();
        writer.WriteMethodCallHeader(
            destination: DBusService,
            path: DBusPath,
            @interface: DBusInterface,
            signature: "su",
            member: "RequestName");
        writer.WriteString(serviceName);
        writer.WriteUInt32(0);
        return writer.CreateMessage();
    }

    private static MessageBuffer BuildRegisterMessage(Connection conn, string serviceName)
    {
        using var writer = conn.GetMessageWriter();
        writer.WriteMethodCallHeader(
            destination: WatcherService,
            path: WatcherPath,
            @interface: WatcherInterface,
            signature: "s",
            member: "RegisterStatusNotifierItem");
        writer.WriteString(serviceName);
        return writer.CreateMessage();
    }

    private void WriteSniProperty(ref MessageWriter writer, string propertyName)
    {
        switch (propertyName)
        {
            case "Category":
                writer.WriteVariantString("Hardware");
                break;
            case "Id":
                writer.WriteVariantString("betterjoy");
                break;
            case "Title":
                writer.WriteVariantString("BetterJoy2");
                break;
            case "Status":
                writer.WriteVariantString("Active");
                break;
            case "WindowId":
                writer.WriteVariantUInt32(0);
                break;
            case "IconName":
                writer.WriteVariantString(_iconName);
                break;
            case "IconThemePath":
                writer.WriteVariantString(_iconThemePath);
                break;
            case "OverlayIconName":
            case "AttentionIconName":
            case "AttentionMovieName":
                writer.WriteVariantString(string.Empty);
                break;
            case "ItemIsMenu":
                writer.WriteVariantBool(false);
                break;
            case "Menu":
                writer.WriteVariantObjectPath(MenuObjectPath);
                break;
            case "ToolTip":
                writer.WriteSignature("(sa(iiay)ss)");
                writer.WriteStructureStart();
                writer.WriteString(_iconName);
                var pixmaps = writer.WriteArrayStart(DBusType.Struct);
                writer.WriteArrayEnd(pixmaps);
                writer.WriteString("BetterJoy2");
                writer.WriteString("Switch 1 & 2 Controller Bridge");
                break;
            case "IconPixmap":
            case "OverlayIconPixmap":
            case "AttentionIconPixmap":
                writer.WriteSignature("a(iiay)");
                var arr = writer.WriteArrayStart(DBusType.Struct);
                writer.WriteArrayEnd(arr);
                break;
            default:
                writer.WriteVariantString(string.Empty);
                break;
        }
    }

    private void WriteAllSniProperties(ref MessageWriter writer)
    {
        var dict = writer.WriteDictionaryStart();
        string[] names =
        [
            "Category", "Id", "Title", "Status", "WindowId",
            "IconName", "IconThemePath", "OverlayIconName", "AttentionIconName",
            "AttentionMovieName", "ItemIsMenu", "Menu", "ToolTip",
            "IconPixmap", "OverlayIconPixmap", "AttentionIconPixmap"
        ];
        foreach (var name in names)
        {
            writer.WriteDictionaryEntryStart();
            writer.WriteString(name);
            WriteSniProperty(ref writer, name);
        }
        writer.WriteDictionaryEnd(dict);
    }

    private void WriteMenuItem(ref MessageWriter writer, int id)
    {
        writer.WriteStructureStart();
        writer.WriteInt32(id);

        var props = writer.WriteDictionaryStart();
        switch (id)
        {
            case 0:
                writer.WriteDictionaryEntryStart();
                writer.WriteString("children-display");
                writer.WriteVariantString("submenu");
                break;
            case 1:
                WriteLabelProp(ref writer, L.T("tray_show"));
                break;
            case 2:
                WriteLabelProp(ref writer, L.T("tray_pair"));
                break;
            case 3:
                writer.WriteDictionaryEntryStart();
                writer.WriteString("type");
                writer.WriteVariantString("separator");
                break;
            case 4:
                WriteLabelProp(ref writer, L.T("tray_quit"));
                break;
        }
        writer.WriteDictionaryEnd(props);

        var children = writer.WriteArrayStart(DBusType.Variant);
        if (id == 0)
        {
            foreach (var childId in new[] { 1, 2, 3, 4 })
            {
                writer.WriteSignature("(ia{sv}av)");
                WriteMenuItem(ref writer, childId);
            }
        }
        writer.WriteArrayEnd(children);
    }

    private static void WriteLabelProp(ref MessageWriter writer, string label)
    {
        writer.WriteDictionaryEntryStart();
        writer.WriteString("label");
        writer.WriteVariantString(label);
    }

    private void HandleMenuActivated(int id)
    {
        if (_disposed) return;
        switch (id)
        {
            case 1: _onShow(); break;
            case 2: _onPair(); break;
            case 4: _onQuit(); break;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        L.LanguageChanged -= _langChangedHandler;

        try { _cts?.Cancel(); } catch { }
        try { _conn?.Dispose(); } catch { }
        _conn = null;
        try { _cts?.Dispose(); } catch { }
        _cts = null;
    }

    private sealed class SniMethodHandler(LinuxStatusNotifierTray owner) : IMethodHandler
    {
        public string Path => SniObjectPath;

        public bool RunMethodHandlerSynchronously(Message message) => true;

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            var iface = context.Request.InterfaceAsString;
            var member = context.Request.MemberAsString;

            if (iface == PropertiesInterface)
            {
                if (member == "Get")
                {
                    var reader = context.Request.GetBodyReader();
                    _ = reader.ReadString();
                    var propName = reader.ReadString();
                    var reply = context.CreateReplyWriter("v");
                    try
                    {
                        owner.WriteSniProperty(ref reply, propName);
                        context.Reply(reply.CreateMessage());
                    }
                    finally
                    {
                        reply.Dispose();
                    }
                    return ValueTask.CompletedTask;
                }

                if (member == "GetAll")
                {
                    var reply = context.CreateReplyWriter("a{sv}");
                    try
                    {
                        owner.WriteAllSniProperties(ref reply);
                        context.Reply(reply.CreateMessage());
                    }
                    finally
                    {
                        reply.Dispose();
                    }
                    return ValueTask.CompletedTask;
                }
            }

            if (iface == SniInterface)
            {
                if (member is "Activate" or "SecondaryActivate" or "ContextMenu" or "Scroll")
                {
                    if (member is "Activate" or "SecondaryActivate")
                    {
                        owner._onShow();
                    }

                    using var reply = context.CreateReplyWriter(null);
                    context.Reply(reply.CreateMessage());
                    return ValueTask.CompletedTask;
                }
            }

            context.ReplyError("org.freedesktop.DBus.Error.UnknownMethod", $"Unknown method {iface}.{member}");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class DbusMenuMethodHandler(LinuxStatusNotifierTray owner) : IMethodHandler
    {
        public string Path => MenuObjectPath;

        public bool RunMethodHandlerSynchronously(Message message) => true;

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            var iface = context.Request.InterfaceAsString;
            var member = context.Request.MemberAsString;

            if (iface == PropertiesInterface)
            {
                if (member == "Get")
                {
                    var reader = context.Request.GetBodyReader();
                    _ = reader.ReadString();
                    var propName = reader.ReadString();
                    using var reply = context.CreateReplyWriter("v");
                    switch (propName)
                    {
                        case "Version": reply.WriteVariantUInt32(3); break;
                        case "TextDirection": reply.WriteVariantString("ltr"); break;
                        case "Status": reply.WriteVariantString("normal"); break;
                        case "IconThemePath":
                            reply.WriteSignature("as");
                            var arr = reply.WriteArrayStart(DBusType.String);
                            if (!string.IsNullOrEmpty(owner._iconThemePath))
                            {
                                reply.WriteString(owner._iconThemePath);
                            }
                            reply.WriteArrayEnd(arr);
                            break;
                        default: reply.WriteVariantString(string.Empty); break;
                    }
                    context.Reply(reply.CreateMessage());
                    return ValueTask.CompletedTask;
                }

                if (member == "GetAll")
                {
                    using var reply = context.CreateReplyWriter("a{sv}");
                    var dict = reply.WriteDictionaryStart();
                    reply.WriteDictionaryEntryStart();
                    reply.WriteString("Version");
                    reply.WriteVariantUInt32(3);
                    reply.WriteDictionaryEntryStart();
                    reply.WriteString("TextDirection");
                    reply.WriteVariantString("ltr");
                    reply.WriteDictionaryEntryStart();
                    reply.WriteString("Status");
                    reply.WriteVariantString("normal");
                    reply.WriteDictionaryEnd(dict);
                    context.Reply(reply.CreateMessage());
                    return ValueTask.CompletedTask;
                }
            }

            if (iface == MenuInterface)
            {
                if (member == "GetLayout")
                {
                    var reader = context.Request.GetBodyReader();
                    var parentId = reader.ReadInt32();
                    var reply = context.CreateReplyWriter("u(ia{sv}av)");
                    try
                    {
                        reply.WriteUInt32(owner._menuRevision);
                        owner.WriteMenuItem(ref reply, parentId);
                        context.Reply(reply.CreateMessage());
                    }
                    finally
                    {
                        reply.Dispose();
                    }
                    return ValueTask.CompletedTask;
                }

                if (member == "GetGroupProperties")
                {
                    var reply = context.CreateReplyWriter("a(ia{sv})");
                    try
                    {
                        var arr = reply.WriteArrayStart(DBusType.Struct);
                        foreach (var id in new[] { 1, 2, 3, 4 })
                        {
                            reply.WriteStructureStart();
                            reply.WriteInt32(id);
                            var props = reply.WriteDictionaryStart();
                            switch (id)
                            {
                                case 1: WriteLabelProp(ref reply, L.T("tray_show")); break;
                                case 2: WriteLabelProp(ref reply, L.T("tray_pair")); break;
                                case 3:
                                    reply.WriteDictionaryEntryStart();
                                    reply.WriteString("type");
                                    reply.WriteVariantString("separator");
                                    break;
                                case 4: WriteLabelProp(ref reply, L.T("tray_quit")); break;
                            }
                            reply.WriteDictionaryEnd(props);
                        }
                        reply.WriteArrayEnd(arr);
                        context.Reply(reply.CreateMessage());
                    }
                    finally
                    {
                        reply.Dispose();
                    }
                    return ValueTask.CompletedTask;
                }

                if (member == "Event")
                {
                    var reader = context.Request.GetBodyReader();
                    var id = reader.ReadInt32();
                    var eventId = reader.ReadString();
                    if (string.Equals(eventId, "clicked", StringComparison.Ordinal))
                    {
                        owner.HandleMenuActivated(id);
                    }
                    using var reply = context.CreateReplyWriter(null);
                    context.Reply(reply.CreateMessage());
                    return ValueTask.CompletedTask;
                }

                if (member == "AboutToShow")
                {
                    using var reply = context.CreateReplyWriter("b");
                    reply.WriteBool(false);
                    context.Reply(reply.CreateMessage());
                    return ValueTask.CompletedTask;
                }

                if (member == "AboutToShowGroup")
                {
                    using var reply = context.CreateReplyWriter("aiai");
                    var arr1 = reply.WriteArrayStart(DBusType.Int32);
                    reply.WriteArrayEnd(arr1);
                    var arr2 = reply.WriteArrayStart(DBusType.Int32);
                    reply.WriteArrayEnd(arr2);
                    context.Reply(reply.CreateMessage());
                    return ValueTask.CompletedTask;
                }
            }

            context.ReplyError("org.freedesktop.DBus.Error.UnknownMethod", $"Unknown method {iface}.{member}");
            return ValueTask.CompletedTask;
        }
    }
}
