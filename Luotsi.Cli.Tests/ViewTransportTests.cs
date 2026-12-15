using System.Buffers.Binary;
using System.Net.Sockets;
using FFmpeg.AutoGen;
using Luotsi.Cli.Errors;
using Luotsi.Cli.Hosts.Android.View;
using Luotsi.Cli.Infrastructure.Processes;
using Luotsi.Cli.Models;
using Luotsi.Cli.View.Backends.Ffmpeg;
using Luotsi.Cli.View.Contracts;
using Luotsi.Cli.View.Recording;
using Luotsi.Cli.View.Rendering;
using Luotsi.Cli.View.Transport;
using Xunit;

namespace Luotsi.Cli.Tests;

public sealed class ViewTransportTests
{
    [Fact]
    public async Task ReadHeaderAsync_Parses_Valid_Stream_Header()
    {
        var stream = new ViewPacketStreamHarness()
            .WriteHeader("h264", 1080, 1920)
            .Build();
        var reader = new ViewPacketStreamReader();

        var header = await reader.ReadHeaderAsync(stream);

        Assert.Equal(ViewPacketStreamReader.CurrentProtocolVersion, header.ProtocolVersion);
        Assert.Equal("h264", header.Codec);
        Assert.Equal(1080, header.Width);
        Assert.Equal(1920, header.Height);
    }

    [Fact]
    public async Task ReadHeaderAsync_Invalid_Magic_Throws()
    {
        var bytes = new byte[ViewPacketStreamReader.StreamHeaderSize];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0, 4), 0x12345678);
        bytes[4] = ViewPacketStreamReader.CurrentProtocolVersion;
        var stream = new MemoryStream(bytes);
        var reader = new ViewPacketStreamReader();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadHeaderAsync(stream));

        Assert.Contains("magic", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ReadPacketsAsync_Parses_Config_Frame_And_StreamEnd()
    {
        var stream = new ViewPacketStreamHarness()
            .WriteHeader("h264", 1080, 1920)
            .WritePacket(ViewPacketType.Config, 1, 0, false, [0x01, 0x02])
            .WritePacket(ViewPacketType.Frame, 2, 33_000, true, [0x03, 0x04, 0x05])
            .WritePacket(ViewPacketType.StreamEnd, 3, 66_000, false, [])
            .Build();
        var reader = new ViewPacketStreamReader();

        await reader.ReadHeaderAsync(stream);
        var packets = await ReadAllAsync(reader.ReadPacketsAsync(stream));

        Assert.Equal(3, packets.Count);
        Assert.Equal(ViewPacketType.Config, packets[0].PacketType);
        Assert.True(packets[1].IsKeyFrame);
        Assert.Equal(ViewPacketType.StreamEnd, packets[2].PacketType);
        Assert.Equal([0x03, 0x04, 0x05], packets[1].Payload.ToArray());
    }

    [Fact]
    public async Task ReadPacketsAsync_Parses_Diagnostic_Packet()
    {
        var payload = """{"phase":"encoder_setup","status":"succeeded"}"""u8.ToArray();
        var stream = new ViewPacketStreamHarness()
            .WriteHeader("h264", 1080, 1920)
            .WritePacket(ViewPacketType.Diagnostic, 7, 123_000, false, payload)
            .Build();
        var reader = new ViewPacketStreamReader();

        await reader.ReadHeaderAsync(stream);
        var packet = Assert.Single(await ReadAllAsync(reader.ReadPacketsAsync(stream)));

        Assert.Equal(ViewPacketType.Diagnostic, packet.PacketType);
        Assert.Equal(7, packet.Sequence);
        Assert.Equal(payload, packet.Payload.ToArray());
    }

    [Fact]
    public async Task ReadPacketsAsync_Skips_Unknown_Packets_And_Continues()
    {
        var stream = new ViewPacketStreamHarness()
            .WriteHeader("h264", 1080, 1920)
            .WritePacket((ViewPacketType)99, 6, 111_000, false, [0xCA, 0xFE])
            .WritePacket(ViewPacketType.Frame, 7, 123_000, true, [0x03, 0x04, 0x05])
            .Build();
        var reader = new ViewPacketStreamReader();

        await reader.ReadHeaderAsync(stream);
        var packet = Assert.Single(await ReadAllAsync(reader.ReadPacketsAsync(stream)));

        Assert.Equal(ViewPacketType.Frame, packet.PacketType);
        Assert.Equal(7, packet.Sequence);
        Assert.True(packet.IsKeyFrame);
        Assert.Equal([0x03, 0x04, 0x05], packet.Payload.ToArray());
    }

    [Fact]
    public async Task AndroidViewBootstrap_StartAsync_Pushes_Forwards_And_Starts_Helper()
    {
        var adb = new FakeAdbClient();
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "38543\n", string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, string.Empty, string.Empty));
        var locator = new FakeAndroidViewHelperPackageLocator(new AndroidViewHelperPackage("C:/tmp/helper.apk", "/data/local/tmp/luotsi-view-server.apk", "dev.luotsi.view.Main", "test-helper"));
        var bootstrap = new AndroidViewBootstrap(new FakeAdbClientFactory(adb), new DefaultProcessRunner(), locator, new FakeUniqueIdGenerator("session123"));
        var phases = new List<ViewStartupPhase>();

        var connection = await bootstrap.StartAsync(new ViewStartRequest("adb", "device-1", 1280, 30, "8M", "h264", ViewCaptureBackends.Screenrecord), phases.Add);

        Assert.Equal("session123", connection.SessionId);
        Assert.Equal("h264", connection.Codec);
        Assert.Equal(ViewPacketStreamReader.CurrentProtocolVersion, connection.ProtocolVersion);
        Assert.Equal(38543, connection.LocalPort);
        Assert.Equal(["push", "C:/tmp/helper.apk", "/data/local/tmp/luotsi-view-server.apk"], adb.RunCommands[0]);
        Assert.Equal(["forward", "tcp:0", "localabstract:luotsi_view_session123"], adb.RunCommands[1]);
        Assert.Contains("CLASSPATH='/data/local/tmp/luotsi-view-server.apk' app_process / 'dev.luotsi.view.Main'", adb.ShellCommands[0], StringComparison.Ordinal);
        Assert.Contains("--codec 'h264'", adb.ShellCommands[0], StringComparison.Ordinal);
        Assert.Contains(phases, phase => phase is {Phase: "helper_resolve", Status: ViewStartupPhaseStatus.Succeeded});
        Assert.Contains(phases, phase => phase is {Phase: "helper_push", Status: ViewStartupPhaseStatus.Succeeded});
        Assert.Contains(phases, phase => phase is {Phase: "adb_forward", Status: ViewStartupPhaseStatus.Succeeded});
        Assert.Contains(phases, phase => phase is {Phase: "screenrecord_process", Status: ViewStartupPhaseStatus.Succeeded});
    }

    [Fact]
    public async Task AndroidViewServerInstaller_VerifyInstalledAsync_Accepts_Short_Service_Component_From_Dump()
    {
        var adb = new FakeAdbClient();
        adb.EnqueueRunResult(new ProcessResult(0, "dev.luotsi.view/.ConsentActivity", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, """
            Service Resolver Table:
              Non-Data Actions:
                  dev.luotsi.view/.CaptureService
            Services:
              ServiceRecord{abc dev.luotsi.view/.CaptureService}
            """, string.Empty));
        var locator = new FakeAndroidViewHelperPackageLocator(new AndroidViewHelperPackage("C:/tmp/helper.apk", "/data/local/tmp/luotsi-view-server.apk", "dev.luotsi.view.Main", "test-helper"));
        var installer = new AndroidViewServerInstaller(adb, locator);

        await installer.VerifyInstalledAsync(locator.Resolve());

        Assert.Equal(["shell", "cmd", "package", "resolve-activity", "--brief", "dev.luotsi.view/.ConsentActivity"], adb.RunCommands[0]);
        Assert.Equal(["shell", "pm", "dump", "dev.luotsi.view"], adb.RunCommands[1]);
    }

    [Fact]
    public async Task AndroidViewServerInstaller_VerifyInstalledAsync_Does_Not_Fail_When_Package_Dump_Omits_Service()
    {
        var adb = new FakeAdbClient();
        adb.EnqueueRunResult(new ProcessResult(0, "dev.luotsi.view/.ConsentActivity", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "Package [dev.luotsi.view]\n", string.Empty));
        var phases = new List<ViewStartupPhase>();
        var locator = new FakeAndroidViewHelperPackageLocator(new AndroidViewHelperPackage("C:/tmp/helper.apk", "/data/local/tmp/luotsi-view-server.apk", "dev.luotsi.view.Main", "test-helper"));
        var installer = new AndroidViewServerInstaller(adb, locator, phases.Add);

        await installer.VerifyInstalledAsync(locator.Resolve());

        Assert.Contains(phases, phase =>
            phase is {Phase: "helper_verify", Status: ViewStartupPhaseStatus.Succeeded} &&
            phase.Detail?.Contains("not listed by package dump", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task AndroidViewBootstrap_StartAsync_ShellQuotes_Screenrecord_Request_Values()
    {
        var adb = new FakeAdbClient();
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "38543\n", string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, string.Empty, string.Empty));
        var locator = new FakeAndroidViewHelperPackageLocator(new AndroidViewHelperPackage("C:/tmp/helper.apk", "/data/local/tmp/luotsi-view-server.apk", "dev.luotsi.view.Main", "test-helper"));
        var bootstrap = new AndroidViewBootstrap(new FakeAdbClientFactory(adb), new DefaultProcessRunner(), locator, new FakeUniqueIdGenerator("session123"));

        await bootstrap.StartAsync(new ViewStartRequest("adb", "device-1", 1280, 30, "8M; input keyevent HOME", "h264", ViewCaptureBackends.Screenrecord));

        Assert.Contains("--video-bit-rate '8M; input keyevent HOME'", adb.ShellCommands[0], StringComparison.Ordinal);
        Assert.DoesNotContain("--video-bit-rate 8M; input keyevent HOME", adb.ShellCommands[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task AndroidViewBootstrap_StopAsync_Removes_Forward_And_Remote_Helper()
    {
        var adb = new FakeAdbClient();
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "38543\n", string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, string.Empty, string.Empty));
        var locator = new FakeAndroidViewHelperPackageLocator(new AndroidViewHelperPackage("C:/tmp/helper.apk", "/data/local/tmp/luotsi-view-server.apk", "dev.luotsi.view.Main", "test-helper"));
        var bootstrap = new AndroidViewBootstrap(new FakeAdbClientFactory(adb), new DefaultProcessRunner(), locator, new FakeUniqueIdGenerator("session123"));

        await bootstrap.StartAsync(new ViewStartRequest("adb", "device-1", 1280, 30, "8M", "h264", ViewCaptureBackends.Screenrecord));
        await bootstrap.StopAsync();

        Assert.Equal(["forward", "--remove", "tcp:38543"], adb.RunCommands[3]);
        Assert.Contains("pkill -f luotsi_view_session123", adb.ShellCommands[1], StringComparison.Ordinal);
        Assert.Contains("rm -f /data/local/tmp/luotsi-view-server.apk", adb.ShellCommands[2], StringComparison.Ordinal);
    }

    [Fact]
    public async Task AndroidViewBootstrap_StartAsync_Cleans_Up_When_Helper_Start_Fails()
    {
        var adb = new FakeAdbClient();
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "38543\n", string.Empty));
        adb.EnqueueShellResult(new ProcessResult(1, string.Empty, "boom"));
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, string.Empty, string.Empty));
        var locator = new FakeAndroidViewHelperPackageLocator(new AndroidViewHelperPackage("C:/tmp/helper.apk", "/data/local/tmp/luotsi-view-server.apk", "dev.luotsi.view.Main", "test-helper"));
        var bootstrap = new AndroidViewBootstrap(new FakeAdbClientFactory(adb), new DefaultProcessRunner(), locator, new FakeUniqueIdGenerator("session123"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => bootstrap.StartAsync(new ViewStartRequest("adb", "device-1", 1280, 30, "8M", "h264", ViewCaptureBackends.Screenrecord)));

        Assert.Contains("view helper start failed", error.Message, StringComparison.Ordinal);
        Assert.Equal(["forward", "--remove", "tcp:38543"], adb.RunCommands[3]);
        Assert.Contains("pkill -f luotsi_view_session123", adb.ShellCommands[1], StringComparison.Ordinal);
        Assert.Contains("rm -f /data/local/tmp/luotsi-view-server.apk", adb.ShellCommands[2], StringComparison.Ordinal);
    }

    [Fact]
    public async Task AndroidViewBootstrap_StartAsync_Uses_Forward_List_Fallback_When_Forwarded_Port_Output_Is_Missing()
    {
        var adb = new FakeAdbClient();
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "device-1 tcp:41237 localabstract:luotsi_view_session123\n", string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, string.Empty, string.Empty));
        var locator = new FakeAndroidViewHelperPackageLocator(new AndroidViewHelperPackage("C:/tmp/helper.apk", "/data/local/tmp/luotsi-view-server.apk", "dev.luotsi.view.Main", "test-helper"));
        var bootstrap = new AndroidViewBootstrap(new FakeAdbClientFactory(adb), new DefaultProcessRunner(), locator, new FakeUniqueIdGenerator("session123"));

        var connection = await bootstrap.StartAsync(new ViewStartRequest("adb", "device-1", 1280, 30, "8M", "h264", ViewCaptureBackends.Screenrecord));

        Assert.Equal(41237, connection.LocalPort);
        Assert.Equal(["forward", "--list"], adb.RunCommands[2]);
    }

    [Fact]
    public async Task AndroidViewBootstrap_StartAsync_Rejects_Unsupported_Codec()
    {
        var adb = new FakeAdbClient();
        var locator = new FakeAndroidViewHelperPackageLocator(new AndroidViewHelperPackage("C:/tmp/helper.apk", "/data/local/tmp/luotsi-view-server.apk", "dev.luotsi.view.Main", "test-helper"));
        var bootstrap = new AndroidViewBootstrap(new FakeAdbClientFactory(adb), new DefaultProcessRunner(), locator, new FakeUniqueIdGenerator("session123"));

        var error = await Assert.ThrowsAsync<UsageException>(() => bootstrap.StartAsync(new ViewStartRequest("adb", "device-1", 1280, 30, "8M", "h265")));

        Assert.Contains("h264", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(adb.RunCommands);
    }

    [Fact]
    public async Task AndroidViewBootstrap_StartAsync_Installs_And_Launches_MediaProjection_Consent_Activity()
    {
        var adb = new FakeAdbClient();
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "dev.luotsi.view/.ConsentActivity\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "Service dev.luotsi.view.CaptureService:\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "38543\n", string.Empty));
        // Leftover capture-service check before consent: none running.
        adb.EnqueueRunResult(NoCaptureServiceRunning());
        adb.EnqueueRunResult(new ProcessResult(0, "device-1 tcp:38543 localabstract:luotsi_view_session123\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "Starting: Intent { cmp=dev.luotsi.view/.ConsentActivity }\n", string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, """
            <?xml version='1.0' encoding='UTF-8' standalone='yes' ?>
            <hierarchy>
              <node text="START NOW" resource-id="android:id/button1" bounds="[1200,625][1353,706]" />
            </hierarchy>
            """, string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, string.Empty, string.Empty));
        var locator = new FakeAndroidViewHelperPackageLocator(new AndroidViewHelperPackage("C:/tmp/helper.apk", "/data/local/tmp/luotsi-view-server.apk", "dev.luotsi.view.Main", "test-helper"));
        var bootstrap = new AndroidViewBootstrap(new FakeAdbClientFactory(adb), new DefaultProcessRunner(), locator, new FakeUniqueIdGenerator("session123"));

        var connection = await bootstrap.StartAsync(new ViewStartRequest("adb", "device-1", 1280, 30, "8M", "h264", ViewCaptureBackends.MediaProjection));

        Assert.Equal(ViewCaptureBackends.MediaProjection, connection.CaptureBackend);
        Assert.Equal(["install", "-r", "C:/tmp/helper.apk"], adb.RunCommands[0]);
        Assert.Equal(["shell", "cmd", "package", "resolve-activity", "--brief", "dev.luotsi.view/.ConsentActivity"], adb.RunCommands[1]);
        Assert.Equal(["shell", "pm", "dump", "dev.luotsi.view"], adb.RunCommands[2]);
        Assert.Equal(["forward", "tcp:0", "localabstract:luotsi_view_session123"], adb.RunCommands[3]);
        Assert.Equal(["shell", "dumpsys", "activity", "services", "dev.luotsi.view/.CaptureService"], adb.RunCommands[4]);
        Assert.Equal(["forward", "--list"], adb.RunCommands[5]);
        Assert.Equal(["shell", "dumpsys", "window"], adb.RunCommands[6]);
        Assert.Equal("shell", adb.RunCommands[7][0]);
        Assert.Equal("am", adb.RunCommands[7][1]);
        Assert.Equal("start", adb.RunCommands[7][2]);
        Assert.Contains("dev.luotsi.view/.ConsentActivity", adb.RunCommands[7], StringComparer.Ordinal);
        Assert.Contains("luotsi_view_session123", adb.RunCommands[7], StringComparer.Ordinal);
        Assert.Contains("uiautomator dump /data/local/tmp/luotsi-view-window.xml", adb.ShellCommands[0], StringComparison.Ordinal);
        Assert.Contains("cat /data/local/tmp/luotsi-view-window.xml", adb.ShellCommands[0], StringComparison.Ordinal);
        Assert.Equal("input tap 1276 665", adb.ShellCommands[1]);
    }

    [Fact]
    public async Task AndroidViewBootstrap_StartAsync_Retries_File_Ui_Dump_For_MediaProjection_Consent()
    {
        var adb = new FakeAdbClient();
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "dev.luotsi.view/.ConsentActivity\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "Service dev.luotsi.view.CaptureService:\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "38543\n", string.Empty));
        // Leftover capture-service check before consent: none running.
        adb.EnqueueRunResult(NoCaptureServiceRunning());
        adb.EnqueueRunResult(new ProcessResult(0, "device-1 tcp:38543 localabstract:luotsi_view_session123\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "Starting: Intent { cmp=dev.luotsi.view/.ConsentActivity }\n", string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, """
            <?xml version='1.0' encoding='UTF-8' standalone='yes' ?>
            <hierarchy />
            """, string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, """
            <?xml version='1.0' encoding='UTF-8' standalone='yes' ?>
            <hierarchy>
              <node text="START NOW" resource-id="android:id/button1" bounds="[1200,625][1353,706]" />
            </hierarchy>
            """, string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, string.Empty, string.Empty));
        var locator = new FakeAndroidViewHelperPackageLocator(new AndroidViewHelperPackage("C:/tmp/helper.apk", "/data/local/tmp/luotsi-view-server.apk", "dev.luotsi.view.Main", "test-helper"));
        var bootstrap = new AndroidViewBootstrap(new FakeAdbClientFactory(adb), new DefaultProcessRunner(), locator, new FakeUniqueIdGenerator("session123"));

        var connection = await bootstrap.StartAsync(new ViewStartRequest("adb", "device-1", 1280, 30, "8M", "h264", ViewCaptureBackends.MediaProjection));

        Assert.Equal(ViewCaptureBackends.MediaProjection, connection.CaptureBackend);
        Assert.Contains("uiautomator dump /data/local/tmp/luotsi-view-window.xml", adb.ShellCommands[0], StringComparison.Ordinal);
        Assert.Contains("cat /data/local/tmp/luotsi-view-window.xml", adb.ShellCommands[0], StringComparison.Ordinal);
        Assert.Contains("uiautomator dump /data/local/tmp/luotsi-view-window.xml", adb.ShellCommands[1], StringComparison.Ordinal);
        Assert.Equal("input tap 1276 665", adb.ShellCommands[2]);
    }

    [Fact]
    public async Task AndroidViewBootstrap_StartAsync_Retries_MediaProjection_Consent_Tap_Until_Dialog_Disappears()
    {
        var adb = new FakeAdbClient();
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "dev.luotsi.view/.ConsentActivity\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "Service dev.luotsi.view.CaptureService:\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "38543\n", string.Empty));
        // Leftover capture-service check before consent: none running.
        adb.EnqueueRunResult(NoCaptureServiceRunning());
        adb.EnqueueRunResult(new ProcessResult(0, "device-1 tcp:38543 localabstract:luotsi_view_session123\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "Starting: Intent { cmp=dev.luotsi.view/.ConsentActivity }\n", string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, MediaProjectionConsentPromptDump(), string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, MediaProjectionConsentPromptDump(), string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, """
            <?xml version='1.0' encoding='UTF-8' standalone='yes' ?>
            <hierarchy />
            """, string.Empty));
        var locator = new FakeAndroidViewHelperPackageLocator(new AndroidViewHelperPackage("C:/tmp/helper.apk", "/data/local/tmp/luotsi-view-server.apk", "dev.luotsi.view.Main", "test-helper"));
        var bootstrap = new AndroidViewBootstrap(new FakeAdbClientFactory(adb), new DefaultProcessRunner(), locator, new FakeUniqueIdGenerator("session123"));

        var connection = await bootstrap.StartAsync(new ViewStartRequest("adb", "device-1", 1280, 30, "8M", "h264", ViewCaptureBackends.MediaProjection));

        Assert.Equal(ViewCaptureBackends.MediaProjection, connection.CaptureBackend);
        Assert.Equal(2, adb.ShellCommands.Count(static command => command == "input tap 1276 665"));
        Assert.Equal(3, adb.ShellCommands.Count(command => command.Contains("uiautomator dump /data/local/tmp/luotsi-view-window.xml", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task AndroidViewBootstrap_StartAsync_Dismisses_Stale_MediaProjection_Consent_Before_New_Request()
    {
        var adb = new FakeAdbClient();
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "dev.luotsi.view/.ConsentActivity\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "Service dev.luotsi.view.CaptureService:\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "38543\n", string.Empty));
        // Leftover capture-service check before consent: none running.
        adb.EnqueueRunResult(NoCaptureServiceRunning());
        adb.EnqueueRunResult(new ProcessResult(0, "device-1 tcp:38543 localabstract:luotsi_view_session123\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "mCurrentFocus=Window{aa19178 u0 Sys2009:com.android.systemui/com.android.systemui.media.MediaProjectionPermissionActivity}\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "Starting: Intent { cmp=dev.luotsi.view/.ConsentActivity }\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, MediaProjectionConsentPromptDump(), string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, """
            <?xml version='1.0' encoding='UTF-8' standalone='yes' ?>
            <hierarchy />
            """, string.Empty));
        var phases = new List<ViewStartupPhase>();
        var locator = new FakeAndroidViewHelperPackageLocator(new AndroidViewHelperPackage("C:/tmp/helper.apk", "/data/local/tmp/luotsi-view-server.apk", "dev.luotsi.view.Main", "test-helper"));
        var bootstrap = new AndroidViewBootstrap(new FakeAdbClientFactory(adb), new DefaultProcessRunner(), locator, new FakeUniqueIdGenerator("session123"));

        await bootstrap.StartAsync(new ViewStartRequest("adb", "device-1", 1280, 30, "8M", "h264", ViewCaptureBackends.MediaProjection), phases.Add);

        Assert.Equal("input keyevent BACK", adb.ShellCommands[0]);
        Assert.Contains("uiautomator dump /data/local/tmp/luotsi-view-window.xml", adb.ShellCommands[1], StringComparison.Ordinal);
        Assert.Equal("input tap 1276 665", adb.ShellCommands[2]);
        Assert.Contains(phases, static phase => phase is {Phase: "mediaprojection_stale_consent", Status: ViewStartupPhaseStatus.Succeeded});
    }

    [Fact]
    public async Task AndroidViewBootstrap_StartAsync_Fallback_Taps_Focused_MediaProjection_Prompt_When_UiDump_Is_Empty()
    {
        var adb = new FakeAdbClient();
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "dev.luotsi.view/.ConsentActivity\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "Service dev.luotsi.view.CaptureService:\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "38543\n", string.Empty));
        // Leftover capture-service check before consent: none running.
        adb.EnqueueRunResult(NoCaptureServiceRunning());
        adb.EnqueueRunResult(new ProcessResult(0, "device-1 tcp:38543 localabstract:luotsi_view_session123\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "Starting: Intent { cmp=dev.luotsi.view/.ConsentActivity }\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, "mCurrentFocus=Window{u0 com.android.systemui/com.android.systemui.media.MediaProjectionPermissionActivity}\n", string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, "Physical size: 1920x1080\n", string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, "mCurrentFocus=Window{u0 dev.example/.MainActivity}\n", string.Empty));
        var locator = new FakeAndroidViewHelperPackageLocator(new AndroidViewHelperPackage("C:/tmp/helper.apk", "/data/local/tmp/luotsi-view-server.apk", "dev.luotsi.view.Main", "test-helper"));
        var bootstrap = new AndroidViewBootstrap(new FakeAdbClientFactory(adb), new DefaultProcessRunner(), locator, new FakeUniqueIdGenerator("session123"));

        var connection = await bootstrap.StartAsync(new ViewStartRequest("adb", "device-1", 1280, 30, "8M", "h264", ViewCaptureBackends.MediaProjection));

        Assert.Equal(ViewCaptureBackends.MediaProjection, connection.CaptureBackend);
        Assert.Contains(adb.ShellCommands, static command => command == "input tap 1280 669");
    }

    [Fact]
    public async Task AndroidViewBootstrap_StartAsync_Reports_PreConsent_Denied_AppOp_As_NonFatal()
    {
        var adb = new FakeAdbClient();
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "dev.luotsi.view/.ConsentActivity\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "Service dev.luotsi.view.CaptureService:\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "38543\n", string.Empty));
        // Leftover capture-service check before consent: none running.
        adb.EnqueueRunResult(NoCaptureServiceRunning());
        adb.EnqueueRunResult(new ProcessResult(0, "device-1 tcp:38543 localabstract:luotsi_view_session123\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "Starting: Intent { cmp=dev.luotsi.view/.ConsentActivity }\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "PROJECT_MEDIA: ignore; rejectTime=+13ms ago\n", string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, MediaProjectionConsentPromptDump(), string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, """
            <?xml version='1.0' encoding='UTF-8' standalone='yes' ?>
            <hierarchy />
            """, string.Empty));
        var phases = new List<ViewStartupPhase>();
        var locator = new FakeAndroidViewHelperPackageLocator(new AndroidViewHelperPackage("C:/tmp/helper.apk", "/data/local/tmp/luotsi-view-server.apk", "dev.luotsi.view.Main", "test-helper"));
        var bootstrap = new AndroidViewBootstrap(new FakeAdbClientFactory(adb), new DefaultProcessRunner(), locator, new FakeUniqueIdGenerator("session123"));

        await bootstrap.StartAsync(new ViewStartRequest("adb", "device-1", 1280, 30, "8M", "h264", ViewCaptureBackends.MediaProjection), phases.Add);

        var appOpsPhase = Assert.Single(phases, static phase => phase is {Phase: "mediaprojection_appops", Status: ViewStartupPhaseStatus.Skipped});
        Assert.Equal(ViewStartupPhaseStatus.Skipped, appOpsPhase.Status);
        Assert.Contains("before consent", appOpsPhase.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("PROJECT_MEDIA: ignore", appOpsPhase.Detail!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AndroidViewBootstrap_StartAsync_Auto_Reports_Consent_Error_When_Consent_Is_Not_Detected()
    {
        var adb = new FakeAdbClient();
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "dev.luotsi.view/.ConsentActivity\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "Service dev.luotsi.view.CaptureService:\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "38543\n", string.Empty));
        // Leftover capture-service check before consent: none running.
        adb.EnqueueRunResult(NoCaptureServiceRunning());
        adb.EnqueueRunResult(new ProcessResult(0, "device-1 tcp:38543 localabstract:luotsi_view_session123\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "Starting: Intent { cmp=dev.luotsi.view/.ConsentActivity }\n", string.Empty));
        for (var i = 0; i < 40; i++)
        {
            adb.EnqueueShellResult(new ProcessResult(0, """
                <?xml version='1.0' encoding='UTF-8' standalone='yes' ?>
                <hierarchy />
                """, string.Empty));
        }
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        var locator = new FakeAndroidViewHelperPackageLocator(new AndroidViewHelperPackage("C:/tmp/helper.apk", "/data/local/tmp/luotsi-view-server.apk", "dev.luotsi.view.Main", "test-helper"));
        var bootstrap = new AndroidViewBootstrap(new FakeAdbClientFactory(adb), new DefaultProcessRunner(), locator, new FakeUniqueIdGenerator("session123"));

        var error = await Assert.ThrowsAsync<MediaProjectionConsentException>(() => bootstrap.StartAsync(new ViewStartRequest("adb", "device-1", 1280, 30, "8M", "h264")));

        Assert.Contains("MediaProjection consent", error.Message, StringComparison.Ordinal);
        Assert.Equal(40, adb.ShellCommands.Count(command => command.Contains("uiautomator dump", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task AndroidViewBootstrap_StartAsync_Explicit_MediaProjection_Reports_Consent_Error_When_Consent_Is_Not_Detected()
    {
        var adb = new FakeAdbClient();
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "dev.luotsi.view/.ConsentActivity\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "Service dev.luotsi.view.CaptureService:\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "38543\n", string.Empty));
        // Leftover capture-service check before consent: none running.
        adb.EnqueueRunResult(NoCaptureServiceRunning());
        adb.EnqueueRunResult(new ProcessResult(0, "device-1 tcp:38543 localabstract:luotsi_view_session123\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "Starting: Intent { cmp=dev.luotsi.view/.ConsentActivity }\n", string.Empty));
        for (var i = 0; i < 40; i++)
        {
            adb.EnqueueShellResult(new ProcessResult(0, """
                <?xml version='1.0' encoding='UTF-8' standalone='yes' ?>
                <hierarchy />
                """, string.Empty));
        }
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueShellResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        var locator = new FakeAndroidViewHelperPackageLocator(new AndroidViewHelperPackage("C:/tmp/helper.apk", "/data/local/tmp/luotsi-view-server.apk", "dev.luotsi.view.Main", "test-helper"));
        var bootstrap = new AndroidViewBootstrap(new FakeAdbClientFactory(adb), new DefaultProcessRunner(), locator, new FakeUniqueIdGenerator("session123"));

        var error = await Assert.ThrowsAsync<MediaProjectionConsentException>(() => bootstrap.StartAsync(new ViewStartRequest("adb", "device-1", 1280, 30, "8M", "h264", ViewCaptureBackends.MediaProjection)));

        Assert.Contains("MediaProjection consent", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AndroidViewBootstrap_StartAsync_Accepts_MediaProjection_Consent_Granted_Without_A_Prompt()
    {
        // #206: on an Android 8.1 device consent came back RESULT_OK with no
        // dialog, the helper's capture service started, and the host waited for a prompt
        // that never appeared until it gave up. The running capture service is the proof.
        var adb = new FakeAdbClient();
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "dev.luotsi.view/.ConsentActivity\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "Service dev.luotsi.view.CaptureService:\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "38543\n", string.Empty));
        adb.EnqueueRunResult(NoCaptureServiceRunning());
        adb.EnqueueRunResult(new ProcessResult(0, "device-1 tcp:38543 localabstract:luotsi_view_session123\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "Starting: Intent { cmp=dev.luotsi.view/.ConsentActivity }\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "PROJECT_MEDIA: allow\n", string.Empty));
        // First attempt: the service has not started yet, and the screen shows the
        // foreground app -- no prompt anywhere.
        adb.EnqueueRunResult(NoCaptureServiceRunning());
        adb.EnqueueShellResult(new ProcessResult(0, """
            <?xml version='1.0' encoding='UTF-8' standalone='yes' ?>
            <hierarchy>
              <node text="Foreground app" resource-id="" bounds="[32,240][820,360]" />
            </hierarchy>
            """, string.Empty));
        // Second attempt: consent was granted silently and the service is up.
        adb.EnqueueRunResult(CaptureServiceRunning());
        var phases = new List<ViewStartupPhase>();
        var locator = new FakeAndroidViewHelperPackageLocator(new AndroidViewHelperPackage("C:/tmp/helper.apk", "/data/local/tmp/luotsi-view-server.apk", "dev.luotsi.view.Main", "test-helper"));
        var bootstrap = new AndroidViewBootstrap(new FakeAdbClientFactory(adb), new DefaultProcessRunner(), locator, new FakeUniqueIdGenerator("session123"));

        var connection = await bootstrap.StartAsync(new ViewStartRequest("adb", "device-1", 1280, 30, "8M", "h264", ViewCaptureBackends.MediaProjection), phases.Add);

        Assert.Equal(ViewCaptureBackends.MediaProjection, connection.CaptureBackend);
        Assert.DoesNotContain(adb.ShellCommands, static command => command.StartsWith("input tap", StringComparison.Ordinal));
        Assert.Equal(1, adb.ShellCommands.Count(static command => command.Contains("uiautomator dump", StringComparison.Ordinal)));
        var consent = Assert.Single(phases, static phase => phase is {Phase: "mediaprojection_consent", Status: ViewStartupPhaseStatus.Succeeded});
        Assert.Contains("without a prompt", consent.Summary, StringComparison.Ordinal);
        Assert.DoesNotContain(phases, static phase => phase.Phase == "mediaprojection_leftover");
    }

    [Fact]
    public async Task AndroidViewBootstrap_StartAsync_Stops_Leftover_Capture_Service_Before_Consent_And_Keeps_Other_Forwards()
    {
        // A killed view session leaves its capture service running; unstopped, it would
        // read as this session's consent. Other luotsi forwards are never removed:
        // `adb forward --list` spans every device (device-2 below) and screenrecord
        // sessions share the socket prefix, so any of them may be live.
        var adb = new FakeAdbClient();
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "dev.luotsi.view/.ConsentActivity\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "Service dev.luotsi.view.CaptureService:\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "38543\n", string.Empty));
        adb.EnqueueRunResult(CaptureServiceRunning());
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "device-1 tcp:40001 localabstract:luotsi_view_oldsession\ndevice-2 tcp:40002 localabstract:luotsi_view_othersession\ndevice-1 tcp:38543 localabstract:luotsi_view_session123\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "Starting: Intent { cmp=dev.luotsi.view/.ConsentActivity }\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "PROJECT_MEDIA: allow\n", string.Empty));
        adb.EnqueueRunResult(CaptureServiceRunning());
        var phases = new List<ViewStartupPhase>();
        var locator = new FakeAndroidViewHelperPackageLocator(new AndroidViewHelperPackage("C:/tmp/helper.apk", "/data/local/tmp/luotsi-view-server.apk", "dev.luotsi.view.Main", "test-helper"));
        var bootstrap = new AndroidViewBootstrap(new FakeAdbClientFactory(adb), new DefaultProcessRunner(), locator, new FakeUniqueIdGenerator("session123"));

        await bootstrap.StartAsync(new ViewStartRequest("adb", "device-1", 1280, 30, "8M", "h264", ViewCaptureBackends.MediaProjection), phases.Add);

        var forceStop = adb.RunCommands.FindIndex(static args => args.SequenceEqual(["shell", "am", "force-stop", "dev.luotsi.view"]));
        var consentStart = adb.RunCommands.FindIndex(static args => args.Length > 2 && args[1] == "am" && args[2] == "start");
        Assert.True(forceStop >= 0, "the leftover capture service was not stopped");
        Assert.True(forceStop < consentStart, "the leftover must be stopped before the consent activity starts");
        Assert.DoesNotContain(adb.RunCommands, static args => args.Length > 1 && args[0] == "forward" && args[1] == "--remove");
        Assert.Contains(phases, static phase => phase is {Phase: "mediaprojection_leftover", Status: ViewStartupPhaseStatus.Succeeded});
        var cleanup = Assert.Single(phases, static phase => phase.Phase == "adb_forward_cleanup" && phase.Status != ViewStartupPhaseStatus.Started);
        Assert.Equal(ViewStartupPhaseStatus.Skipped, cleanup.Status);
        Assert.Contains("tcp:40002", cleanup.Detail!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AndroidViewBootstrap_StartAsync_Leaves_Other_Forwards_When_No_Leftover_Capture_Service_Runs()
    {
        // Without a stopped leftover, another forward may belong to a live session.
        var adb = new FakeAdbClient();
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "dev.luotsi.view/.ConsentActivity\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "Service dev.luotsi.view.CaptureService:\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "38543\n", string.Empty));
        adb.EnqueueRunResult(NoCaptureServiceRunning());
        adb.EnqueueRunResult(new ProcessResult(0, "device-1 tcp:40001 localabstract:luotsi_view_oldsession\ndevice-1 tcp:38543 localabstract:luotsi_view_session123\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, string.Empty, string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "Starting: Intent { cmp=dev.luotsi.view/.ConsentActivity }\n", string.Empty));
        adb.EnqueueRunResult(new ProcessResult(0, "PROJECT_MEDIA: allow\n", string.Empty));
        adb.EnqueueRunResult(CaptureServiceRunning());
        var phases = new List<ViewStartupPhase>();
        var locator = new FakeAndroidViewHelperPackageLocator(new AndroidViewHelperPackage("C:/tmp/helper.apk", "/data/local/tmp/luotsi-view-server.apk", "dev.luotsi.view.Main", "test-helper"));
        var bootstrap = new AndroidViewBootstrap(new FakeAdbClientFactory(adb), new DefaultProcessRunner(), locator, new FakeUniqueIdGenerator("session123"));

        await bootstrap.StartAsync(new ViewStartRequest("adb", "device-1", 1280, 30, "8M", "h264", ViewCaptureBackends.MediaProjection), phases.Add);

        Assert.DoesNotContain(adb.RunCommands, static args => args.Length > 1 && args[0] == "forward" && args[1] == "--remove");
        Assert.DoesNotContain(adb.RunCommands, static args => args.SequenceEqual(["shell", "am", "force-stop", "dev.luotsi.view"]));
        Assert.Contains(phases, static phase => phase is {Phase: "adb_forward_cleanup", Status: ViewStartupPhaseStatus.Skipped} && phase.Summary.Contains("left in place", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("ACTIVITY MANAGER SERVICES (dumpsys activity services)\n  (nothing)\n", false)]
    [InlineData("  * ServiceRecord{919527c u0 dev.luotsi.view/.CaptureService}\n", true)]
    [InlineData("  * ServiceRecord{1 u0 com.example/.OtherService}\n", false)]
    [InlineData("", false)]
    public void ConsentApprover_Recognises_Only_The_Helper_Capture_Service_Record(string dumpsys, bool expected)
    {
        Assert.Equal(expected, AndroidMediaProjectionConsentApprover.IsCaptureServiceRecordPresent(dumpsys, "dev.luotsi.view/.CaptureService"));
    }

    private static ProcessResult NoCaptureServiceRunning() =>
        new(0, "ACTIVITY MANAGER SERVICES (dumpsys activity services)\n  (nothing)\n", string.Empty);

    private static ProcessResult CaptureServiceRunning() =>
        new(0, """
            ACTIVITY MANAGER SERVICES (dumpsys activity services)
              User 0 active services:
              * ServiceRecord{919527c u0 dev.luotsi.view/.CaptureService}
                intent={act=dev.luotsi.view.action.START_CAPTURE cmp=dev.luotsi.view/.CaptureService}
            """, string.Empty);

    private static string MediaProjectionConsentPromptDump() =>
        """
        <?xml version='1.0' encoding='UTF-8' standalone='yes' ?>
        <hierarchy>
          <node text="CANCEL" resource-id="android:id/button2" bounds="[1084,625][1200,706]" />
          <node text="START NOW" resource-id="android:id/button1" bounds="[1200,625][1353,706]" />
        </hierarchy>
        """;

    [Fact]
    public void AndroidViewHelperPackageLocator_Uses_Default_Project_Output_When_Environment_Is_Missing()
    {
        var fileSystem = new FakeFileSystem();
        var expectedPath = Path.GetFullPath(Path.Join(Directory.GetCurrentDirectory(), "Luotsi.ViewServer.Android", "app", "build", "outputs", "apk", "release", "app-release.apk"));
        fileSystem.AddFile(expectedPath, "apk");
        var locator = new AndroidViewHelperPackageLocator(new FakeEnvironmentVariables(new Dictionary<string, string>()), fileSystem);

        var package = locator.Resolve();

        Assert.Equal(expectedPath, package.LocalPath);
        Assert.Equal("/data/local/tmp/luotsi-view-server.apk", package.RemotePath);
    }

    [Fact]
    public void AndroidViewHelperPackageLocator_Uses_Published_App_Project_Output_When_Environment_Is_Missing()
    {
        var fileSystem = new FakeFileSystem();
        var expectedPath = Path.GetFullPath(Path.Join(AppContext.BaseDirectory, "Luotsi.ViewServer.Android", "app", "build", "outputs", "apk", "release", "app-release.apk"));
        fileSystem.AddFile(expectedPath, "apk");
        var locator = new AndroidViewHelperPackageLocator(new FakeEnvironmentVariables(new Dictionary<string, string>()), fileSystem);

        var package = locator.Resolve();

        Assert.Equal(expectedPath, package.LocalPath);
        Assert.Equal("/data/local/tmp/luotsi-view-server.apk", package.RemotePath);
        Assert.Equal("repository_default", package.ResolutionSource);
    }

    [Fact]
    public void AndroidViewHelperPackageLocator_Missing_Helper_Message_Points_To_Setup_And_Release_Bundle()
    {
        var fileSystem = new FakeFileSystem();
        var locator = new AndroidViewHelperPackageLocator(new FakeEnvironmentVariables(new Dictionary<string, string>()), fileSystem);

        var error = Assert.Throws<InvalidOperationException>(locator.Resolve);

        Assert.Contains("luotsi view setup --device <serial> --fix", error.Message, StringComparison.Ordinal);
        Assert.Contains("LUOTSI_VIEW_HELPER_APK", error.Message, StringComparison.Ordinal);
        Assert.Contains("release bundle", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LibavNativeLibraryLoader_Prefers_Configured_Root_And_Caches_Result()
    {
        var configured = Path.GetFullPath("ffmpeg-custom");
        var binder = new FakeLibavNativeLibraryBinder();
        binder.SucceedFor(configured);
        var loader = new LibavNativeLibraryLoader(
            new FakeEnvironmentVariables(new Dictionary<string, string>
            {
                ["LUOTSI_FFMPEG_ROOT"] = configured
            }),
            binder);

        var firstRoot = loader.EnsureLoaded();
        var secondRoot = loader.EnsureLoaded();

        Assert.Equal(configured, firstRoot);
        Assert.Equal(firstRoot, secondRoot);
        Assert.Equal([configured], binder.AttemptedRoots);
    }

    [Fact]
    public void LibavNativeLibraryLoader_Uses_Bin_Subdirectory_When_Configured_Root_Is_Ffmpeg_Home()
    {
        var configuredRoot = Path.GetFullPath("C:\\tools\\ffmpeg");
        var expectedRoot = Path.Join(configuredRoot, "bin");
        var binder = new FakeLibavNativeLibraryBinder();
        binder.SucceedFor(expectedRoot);
        var loader = new LibavNativeLibraryLoader(
            new FakeEnvironmentVariables(new Dictionary<string, string>
            {
                ["LUOTSI_FFMPEG_ROOT"] = configuredRoot
            }),
            binder);

        var resolvedRoot = loader.EnsureLoaded();

        Assert.Equal(expectedRoot, resolvedRoot);
        // The home folder holds no libraries, so it is skipped rather than bound: a failed
        // bind would poison FFmpeg.AutoGen 9's bindings for bin/ as well (#207).
        Assert.Equal([expectedRoot], binder.AttemptedRoots);
    }

    [Fact]
    public void LibavNativeLibraryLoader_Prefers_Published_App_Ffmpeg_Before_Working_Directory()
    {
        var appFfmpeg = Path.GetFullPath(Path.Join(AppContext.BaseDirectory, "ffmpeg", "bin"));
        var binder = new FakeLibavNativeLibraryBinder();
        binder.SucceedFor(appFfmpeg);
        var loader = new LibavNativeLibraryLoader(
            new FakeEnvironmentVariables(new Dictionary<string, string>()),
            binder);

        var resolvedRoot = loader.EnsureLoaded();

        Assert.Equal(appFfmpeg, resolvedRoot);
        Assert.Equal(appFfmpeg, binder.AttemptedRoots[0]);
        Assert.Single(binder.AttemptedRoots);
    }

    [Fact]
    public void LibavNativeLibraryLoader_Missing_Libraries_Throws_Clear_Error()
    {
        var loader = new LibavNativeLibraryLoader(
            new FakeEnvironmentVariables(new Dictionary<string, string>()),
            new FakeLibavNativeLibraryBinder());

        var error = Assert.Throws<InvalidOperationException>(loader.EnsureLoaded);

        Assert.Contains("LUOTSI_FFMPEG_ROOT", error.Message, StringComparison.Ordinal);
        Assert.Contains("ffmpeg", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LibavNativeLibraryLoader_Falls_Back_Past_A_Candidate_Without_Libraries_When_Bindings_Poison()
    {
        // #207: with FFmpeg.AutoGen 9 one failed bind poisons every later bind, so the
        // loader must never bind a candidate that lacks the library files.
        var configured = Path.GetFullPath("C:\\ffmpeg-missing");
        var appFfmpeg = Path.GetFullPath(Path.Join(AppContext.BaseDirectory, "ffmpeg", "bin"));
        var binder = new FakeLibavNativeLibraryBinder { PoisonAfterFirstFailure = true };
        binder.SucceedFor(appFfmpeg);
        var loader = new LibavNativeLibraryLoader(
            new FakeEnvironmentVariables(new Dictionary<string, string>
            {
                ["LUOTSI_FFMPEG_ROOT"] = configured
            }),
            binder);

        var resolvedRoot = loader.EnsureLoaded();

        Assert.Equal(appFfmpeg, resolvedRoot);
        Assert.DoesNotContain(configured, binder.AttemptedRoots);
        Assert.Equal([appFfmpeg], binder.AttemptedRoots);
    }

    [Fact]
    public void LibavNativeLibraryLoader_Stops_At_The_First_Bind_Failure_And_Reports_Its_Cause()
    {
        // The files are there but do not bind (a broken or mismatched library). Later
        // candidates would only fail with poisoned NotSupportedExceptions, so stop here
        // and surface the real error.
        var broken = Path.GetFullPath("C:\\ffmpeg-broken");
        var appFfmpeg = Path.GetFullPath(Path.Join(AppContext.BaseDirectory, "ffmpeg", "bin"));
        var binder = new FakeLibavNativeLibraryBinder { PoisonAfterFirstFailure = true };
        binder.PresentButBrokenFor(broken);
        binder.SucceedFor(appFfmpeg);
        var loader = new LibavNativeLibraryLoader(
            new FakeEnvironmentVariables(new Dictionary<string, string>
            {
                ["LUOTSI_FFMPEG_ROOT"] = broken
            }),
            binder);

        var error = Assert.Throws<InvalidOperationException>(loader.EnsureLoaded);

        Assert.Equal([broken], binder.AttemptedRoots);
        Assert.Contains($"Binding failed for {broken}", error.Message, StringComparison.Ordinal);
        Assert.Contains("DllNotFoundException", error.Message, StringComparison.Ordinal);
        Assert.Contains("Missing native libraries", error.Message, StringComparison.Ordinal);
        Assert.IsType<DllNotFoundException>(error.InnerException);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LibavNativeLibraryLoader_Preserves_First_Bind_Failure_On_Retry(bool sameLoader)
    {
        var broken = Path.GetFullPath("ffmpeg-broken");
        var environment = new FakeEnvironmentVariables(new Dictionary<string, string>
        {
            ["LUOTSI_FFMPEG_ROOT"] = broken
        });
        var binder = new FakeLibavNativeLibraryBinder { PoisonAfterFirstFailure = true };
        binder.PresentButBrokenFor(broken);
        var loader = new LibavNativeLibraryLoader(environment, binder);

        var first = Assert.Throws<InvalidOperationException>(loader.EnsureLoaded);
        var retry = sameLoader ? loader : new LibavNativeLibraryLoader(environment, binder);
        var second = Assert.Throws<InvalidOperationException>(retry.EnsureLoaded);

        Assert.Contains("DllNotFoundException", first.Message, StringComparison.Ordinal);
        Assert.Equal(first.Message, second.Message);
        Assert.IsType<DllNotFoundException>(second.InnerException);
        Assert.Equal([broken], binder.AttemptedRoots);

        var independent = new FakeLibavNativeLibraryBinder();
        independent.SucceedFor(broken);
        Assert.Equal(broken, new LibavNativeLibraryLoader(environment, independent).EnsureLoaded());
    }

    [Fact]
    public void LibavNativeLibraryLoader_Error_Names_The_Required_Libraries_And_Why_Each_Candidate_Was_Skipped()
    {
        var configured = Path.GetFullPath("C:\\ffmpeg-missing");
        var loader = new LibavNativeLibraryLoader(
            new FakeEnvironmentVariables(new Dictionary<string, string>
            {
                ["LUOTSI_FFMPEG_ROOT"] = configured
            }),
            new FakeLibavNativeLibraryBinder());

        var error = Assert.Throws<InvalidOperationException>(loader.EnsureLoaded);

        Assert.Contains("Required: avutil-61.dll, swresample-7.dll, avcodec-63.dll, swscale-10.dll", error.Message, StringComparison.Ordinal);
        Assert.Contains($"{configured} (missing avutil-61.dll, swresample-7.dll, avcodec-63.dll, swscale-10.dll)", error.Message, StringComparison.Ordinal);
        Assert.Contains("<process-path> (bind failed: DllNotFoundException", error.Message, StringComparison.Ordinal);
        Assert.Contains("No probed directory contains avutil-61.dll, swresample-7.dll, avcodec-63.dll, swscale-10.dll", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DefaultLibavNativeLibraryBinder_Reports_Missing_Library_Files_By_Their_Platform_Names()
    {
        var binder = new DefaultLibavNativeLibraryBinder();
        var expected = new[]
        {
            DefaultLibavNativeLibraryBinder.NativeLibraryFileName("avutil", ffmpeg.LibraryVersionMap["avutil"]),
            DefaultLibavNativeLibraryBinder.NativeLibraryFileName("swresample", ffmpeg.LibraryVersionMap["swresample"]),
            DefaultLibavNativeLibraryBinder.NativeLibraryFileName("avcodec", ffmpeg.LibraryVersionMap["avcodec"]),
            DefaultLibavNativeLibraryBinder.NativeLibraryFileName("swscale", ffmpeg.LibraryVersionMap["swscale"]),
        };
        Assert.Equal(expected, binder.RequiredLibraries);

        var directory = Directory.CreateTempSubdirectory("luotsi-ffmpeg-");
        try
        {
            Assert.Equal(expected, binder.GetMissingLibraries(directory.FullName));

            foreach (var file in expected)
            {
                File.WriteAllBytes(Path.Join(directory.FullName, file), []);
            }

            Assert.Empty(binder.GetMissingLibraries(directory.FullName));

            File.Delete(Path.Join(directory.FullName, expected[1]));
            Assert.Equal([expected[1]], binder.GetMissingLibraries(directory.FullName));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void DefaultLibavNativeLibraryBinder_Uses_The_FFmpeg_AutoGen_Platform_File_Names()
    {
        var name = DefaultLibavNativeLibraryBinder.NativeLibraryFileName("avutil", 61);
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal("avutil-61.dll", name);
        }
        else if (OperatingSystem.IsMacOS())
        {
            Assert.Equal("libavutil.61.dylib", name);
        }
        else
        {
            Assert.Equal("libavutil.so.61", name);
        }
    }

    [Fact]
    public async Task LibavViewBackend_Decodes_Frames_And_Initializes_Renderer()
    {
        var decoder = new FakeLibavVideoDecoder();
        decoder.EnqueueDecodedFrames([]);
        decoder.EnqueueDecodedFrames([
            new ViewFrame(1, 33_000, 1080, 1920, "AV_PIX_FMT_YUV420P", null)
        ]);
        decoder.EnqueueFlushedFrames([
            new ViewFrame(2, 66_000, 1080, 1920, "AV_PIX_FMT_YUV420P", null)
        ]);
        var renderer = new FakeViewRenderer();
        var backend = new LibavViewBackend(new FakeLibavVideoDecoderFactory(decoder));
        await backend.InitializeAsync(new ViewConnectionInfo("session", "h264", 1, 1080, 1920, 27183, "helper", "adb-forward"), renderer, null);

        await backend.RunAsync(GetPackets(
            new ViewPacket(ViewPacketType.Config, 1, 0, false, new byte[] { 0x01 }),
            new ViewPacket(ViewPacketType.Frame, 2, 33_000, true, new byte[] { 0x02 }),
            new ViewPacket(ViewPacketType.StreamEnd, 3, 66_000, false, Array.Empty<byte>())));

        Assert.Equal(2, decoder.DecodedPackets.Count);
        Assert.Equal(1, decoder.FlushCount);
        Assert.NotNull(renderer.DisplayInfo);
        Assert.Equal("AV_PIX_FMT_YUV420P", renderer.DisplayInfo!.PixelFormat);
        Assert.Equal(2, renderer.PresentedFrames.Count);
        Assert.NotEmpty(renderer.StatsUpdates);
        Assert.Equal(2, renderer.StatsUpdates[^1].DecodedFrames);
        Assert.Equal(2, renderer.StatsUpdates[^1].PresentedFrames);
    }

    [Fact]
    public async Task LibavViewBackend_RotationReset_Flushes_And_Resets_Decoder()
    {
        var decoder = new FakeLibavVideoDecoder();
        decoder.EnqueueDecodedFrames([]);
        decoder.EnqueueFlushedFrames([
            new ViewFrame(1, 0, 1080, 1920, "AV_PIX_FMT_YUV420P", null)
        ]);
        decoder.EnqueueFlushedFrames([]);
        var backend = new LibavViewBackend(new FakeLibavVideoDecoderFactory(decoder));
        await backend.InitializeAsync(new ViewConnectionInfo("session", "h264", 1, 1080, 1920, 27183, "helper", "adb-forward"), null, null);

        await backend.RunAsync(GetPackets(
            new ViewPacket(ViewPacketType.Config, 1, 0, false, new byte[] { 0x01 }),
            new ViewPacket(ViewPacketType.RotationReset, 2, 0, false, Array.Empty<byte>()),
            new ViewPacket(ViewPacketType.StreamEnd, 3, 0, false, Array.Empty<byte>())));

        Assert.Equal(1, decoder.ResetCount);
        Assert.Equal(2, decoder.FlushCount);
    }

    [Fact]
    public async Task LibavViewBackend_Ignores_Empty_Compressed_Packets()
    {
        var decoder = new FakeLibavVideoDecoder();
        var backend = new LibavViewBackend(new FakeLibavVideoDecoderFactory(decoder));
        await backend.InitializeAsync(new ViewConnectionInfo("session", "h264", 1, 1080, 1920, 27183, "helper", "adb-forward"), null, null);

        await backend.RunAsync(GetPackets(
            new ViewPacket(ViewPacketType.Config, 1, 0, false, Array.Empty<byte>()),
            new ViewPacket(ViewPacketType.Frame, 2, 0, false, Array.Empty<byte>()),
            new ViewPacket(ViewPacketType.StreamEnd, 3, 0, false, Array.Empty<byte>())));

        Assert.Empty(decoder.DecodedPackets);
        Assert.Equal(1, decoder.FlushCount);
    }

    [Fact]
    public async Task AnnexBViewRecorder_Writes_Config_And_Frame_Packets_To_Output()
    {
        var fileSystem = new FakeFileSystem();
        var outputPath = Path.GetFullPath("capture.h264");
        var recorder = new AnnexBViewRecorder(fileSystem, outputPath);

        await recorder.InitializeAsync(new ViewConnectionInfo("session", "h264", 1, 1080, 1920, 27183, "helper", "adb-forward"));
        await recorder.WritePacketAsync(new ViewPacket(ViewPacketType.Config, 1, 0, false, new byte[] { 0x01, 0x02 }));
        await recorder.WritePacketAsync(new ViewPacket(ViewPacketType.Frame, 2, 33_000, true, new byte[] { 0x03, 0x04 }));
        await recorder.WritePacketAsync(new ViewPacket(ViewPacketType.StreamEnd, 3, 66_000, false, Array.Empty<byte>()));
        await recorder.CompleteAsync();

        Assert.True(fileSystem.FileExists(outputPath));
        Assert.Equal(new byte[] { 0x01, 0x02, 0x03, 0x04 }, fileSystem.ReadBytes(outputPath));
    }

    [Fact]
    public void DefaultViewRecorderFactory_Rejects_Unsupported_Output_Extensions()
    {
        var factory = new DefaultViewRecorderFactory(new FakeFileSystem(), new FakeProcessRunner(), new FakeEnvironmentVariables(new Dictionary<string, string>()));

        var error = Assert.Throws<UsageException>(() => factory.Create(new ViewOptions("device-1", "adb", "h264", "ffmpeg", true, "capture.avi", 1600, 60, "8M", false, false)));

        Assert.Contains(".mp4", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DefaultViewRecorderFactory_Creates_FfmpegMuxingRecorder_For_Container_Output()
    {
        var fileSystem = new FakeFileSystem();
        var ffmpegPath = Path.GetFullPath(Path.Join("C:\\tools\\ffmpeg\\bin", "ffmpeg.exe"));
        fileSystem.AddFile(ffmpegPath, string.Empty);
        var factory = new DefaultViewRecorderFactory(
            fileSystem,
            new FakeProcessRunner(),
            new FakeEnvironmentVariables(new Dictionary<string, string>
            {
                ["LUOTSI_FFMPEG_ROOT"] = Path.GetDirectoryName(ffmpegPath)!
            }));

        var recorder = factory.Create(new ViewOptions("device-1", "adb", "h264", "ffmpeg", true, "capture.mp4", 1600, 60, "8M", false, false));

        Assert.IsType<FfmpegMuxingViewRecorder>(recorder);
    }

    [Fact]
    public void DefaultViewRecorderFactory_Creates_FfmpegMuxingRecorder_When_FfmpegRoot_Points_To_Ffmpeg_Home()
    {
        var fileSystem = new FakeFileSystem();
        var ffmpegRoot = Path.GetFullPath("C:\\tools\\ffmpeg");
        var ffmpegPath = Path.Join(ffmpegRoot, "bin", "ffmpeg.exe");
        fileSystem.AddFile(ffmpegPath, string.Empty);
        var factory = new DefaultViewRecorderFactory(
            fileSystem,
            new FakeProcessRunner(),
            new FakeEnvironmentVariables(new Dictionary<string, string>
            {
                ["LUOTSI_FFMPEG_ROOT"] = ffmpegRoot
            }));

        var recorder = factory.Create(new ViewOptions("device-1", "adb", "h264", "ffmpeg", true, "capture.mp4", 1600, 60, "8M", false, false));

        Assert.IsType<FfmpegMuxingViewRecorder>(recorder);
    }

    [Fact]
    public async Task FfmpegMuxingViewRecorder_Invokes_Ffmpeg_To_Remux_Raw_Capture()
    {
        var fileSystem = new FakeFileSystem();
        var processRunner = new FakeProcessRunner();
        processRunner.EnqueueResult(new ProcessResult(0, string.Empty, string.Empty));
        var ffmpegPath = Path.GetFullPath(Path.Join("C:\\tools\\ffmpeg\\bin", "ffmpeg.exe"));
        fileSystem.AddFile(ffmpegPath, string.Empty);
        var recorder = new FfmpegMuxingViewRecorder(fileSystem, processRunner, ffmpegPath, Path.GetFullPath("capture.mkv"), 60);

        await recorder.InitializeAsync(new ViewConnectionInfo("session", "h264", 1, 1080, 1920, 27183, "helper", "adb-forward"));
        await recorder.WritePacketAsync(new ViewPacket(ViewPacketType.Config, 1, 0, false, new byte[] { 0x00, 0x00, 0x00, 0x01, 0x67 }));
        await recorder.WritePacketAsync(new ViewPacket(ViewPacketType.Frame, 2, 33_000, true, new byte[] { 0x00, 0x00, 0x00, 0x01, 0x65 }));
        await recorder.CompleteAsync();

        var call = Assert.Single(processRunner.Calls);
        Assert.Equal(ffmpegPath, call.FileName);
        Assert.Contains("-f", call.Args, StringComparer.Ordinal);
        Assert.Contains("h264", call.Args, StringComparer.Ordinal);
        Assert.Contains("-c:v", call.Args, StringComparer.Ordinal);
        Assert.Contains("copy", call.Args, StringComparer.Ordinal);
        Assert.Contains(Path.GetFullPath("capture.mkv"), call.Args, StringComparer.OrdinalIgnoreCase);
        Assert.Single(fileSystem.DeletedFiles);
    }

    [Fact]
    public async Task NativeWindowViewRenderer_Presents_Frames_To_Window_Surface()
    {
        var windowSurface = new FakeViewWindowSurface();
        var interactions = new RecordingViewInteractionHandler();
        var renderer = new NativeWindowViewRenderer(new FakeViewWindowSurfaceFactory(windowSurface), interactions.HandleAsync);
        var frame = new ViewFrame(1, 33_000, 2, 1, "AV_PIX_FMT_BGRA", null)
        {
            PixelData = new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08 },
            RowStride = 8
        };
        await renderer.InitializeAsync(new ViewDisplayInfo(2, 1, "h264", "AV_PIX_FMT_BGRA"));

        await renderer.PresentAsync(frame);
        await renderer.DisposeAsync();

        Assert.Equal("Luotsi View", windowSurface.Title);
        Assert.NotNull(windowSurface.DisplayInfo);
        Assert.Single(windowSurface.PresentedFrames);
        Assert.Equal([0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08], windowSurface.PresentedFrames[0].PixelData.ToArray());
        Assert.True(windowSurface.Disposed);
    }

    [Fact]
    public async Task NativeWindowViewRenderer_Forwards_Window_Options_To_Surface()
    {
        var windowSurface = new FakeViewWindowSurface();
        var interactions = new RecordingViewInteractionHandler();
        var renderer = new NativeWindowViewRenderer(
            new FakeViewWindowSurfaceFactory(windowSurface),
            interactions.HandleAsync,
            new ViewWindowOptions(AlwaysOnTop: true));

        await renderer.InitializeAsync(new ViewDisplayInfo(2, 1, "h264", "AV_PIX_FMT_BGRA"));

        Assert.True(windowSurface.Options?.AlwaysOnTop);
    }

    [Fact]
    public async Task NativeWindowViewRenderer_Forwards_Stats_To_Window_Surface()
    {
        var windowSurface = new FakeViewWindowSurface();
        var interactions = new RecordingViewInteractionHandler();
        var renderer = new NativeWindowViewRenderer(new FakeViewWindowSurfaceFactory(windowSurface), interactions.HandleAsync);
        var stats = new ViewStats(12, 12, 0, 59.9d, 59.7d, 84);
        await renderer.InitializeAsync(new ViewDisplayInfo(1600, 900, "h264", "AV_PIX_FMT_BGRA"));

        await renderer.UpdateStatsAsync(stats);

        Assert.Equal(stats, windowSurface.Stats);
    }

    [Fact]
    public async Task NativeWindowViewRenderer_Maps_Clicks_To_Relative_TapPoint()
    {
        var windowSurface = new FakeViewWindowSurface();
        var interactions = new RecordingViewInteractionHandler();
        var renderer = new NativeWindowViewRenderer(new FakeViewWindowSurfaceFactory(windowSurface), interactions.HandleAsync);
        await renderer.InitializeAsync(new ViewDisplayInfo(1600, 900, "h264", "AV_PIX_FMT_BGRA"));
        await renderer.PresentAsync(new ViewFrame(1, 33_000, 1600, 900, "AV_PIX_FMT_BGRA", null)
        {
            PixelData = new byte[] { 0x01, 0x02, 0x03, 0x04 },
            RowStride = 6400
        });

        await windowSurface.RaisePointerAsync(new ViewPointerEvent(400, 225, 800, 450));

        var request = Assert.IsType<ViewTapRequest>(Assert.Single(interactions.Requests));
        Assert.Equal(0.5, request.XRatio, 3);
        Assert.Equal(0.5, request.YRatio, 3);
    }

    [Fact]
    public async Task NativeWindowViewRenderer_Ignores_Clicks_Outside_Letterboxed_Frame()
    {
        var windowSurface = new FakeViewWindowSurface();
        var interactions = new RecordingViewInteractionHandler();
        var renderer = new NativeWindowViewRenderer(new FakeViewWindowSurfaceFactory(windowSurface), interactions.HandleAsync);
        await renderer.InitializeAsync(new ViewDisplayInfo(1600, 900, "h264", "AV_PIX_FMT_BGRA"));
        await renderer.PresentAsync(new ViewFrame(1, 33_000, 1600, 900, "AV_PIX_FMT_BGRA", null)
        {
            PixelData = new byte[] { 0x01, 0x02, 0x03, 0x04 },
            RowStride = 6400
        });

        await windowSurface.RaisePointerAsync(new ViewPointerEvent(10, 10, 800, 800));

        Assert.Empty(interactions.Requests);
    }

    [Fact]
    public async Task NativeWindowViewRenderer_Maps_Clicks_When_Window_Is_Larger_Than_Source_Without_Upscaling()
    {
        var windowSurface = new FakeViewWindowSurface();
        var interactions = new RecordingViewInteractionHandler();
        var renderer = new NativeWindowViewRenderer(new FakeViewWindowSurfaceFactory(windowSurface), interactions.HandleAsync);
        await renderer.InitializeAsync(new ViewDisplayInfo(1600, 900, "h264", "AV_PIX_FMT_BGRA"));
        await renderer.PresentAsync(new ViewFrame(1, 33_000, 1600, 900, "AV_PIX_FMT_BGRA", null)
        {
            PixelData = new byte[] { 0x01, 0x02, 0x03, 0x04 },
            RowStride = 6400
        });

        await windowSurface.RaisePointerAsync(new ViewPointerEvent(1000, 600, 2000, 1200));

        var request = Assert.IsType<ViewTapRequest>(Assert.Single(interactions.Requests));
        Assert.Equal(0.5, request.XRatio, 3);
        Assert.Equal(0.5, request.YRatio, 3);
    }

    [Fact]
    public async Task NativeWindowViewRenderer_Forwards_Screenshot_Command_To_DeviceHost()
    {
        var windowSurface = new FakeViewWindowSurface();
        var interactions = new RecordingViewInteractionHandler();
        var renderer = new NativeWindowViewRenderer(new FakeViewWindowSurfaceFactory(windowSurface), interactions.HandleAsync);
        await renderer.InitializeAsync(new ViewDisplayInfo(1600, 900, "h264", "AV_PIX_FMT_BGRA"));

        await windowSurface.RaiseCommandAsync(ViewWindowCommand.TakeScreenshot);

        var request = Assert.IsType<ViewWindowCommandRequest>(Assert.Single(interactions.Requests));
        Assert.Equal(ViewWindowCommand.TakeScreenshot, request.Command);
    }

    [Fact]
    public async Task NativeWindowViewRenderer_Maps_Clicks_In_Fill_Mode()
    {
        var windowSurface = new FakeViewWindowSurface();
        var interactions = new RecordingViewInteractionHandler();
        var renderer = new NativeWindowViewRenderer(new FakeViewWindowSurfaceFactory(windowSurface), interactions.HandleAsync);
        await renderer.InitializeAsync(new ViewDisplayInfo(1600, 900, "h264", "AV_PIX_FMT_BGRA"));
        await renderer.PresentAsync(new ViewFrame(1, 33_000, 1600, 900, "AV_PIX_FMT_BGRA", null)
        {
            PixelData = new byte[] { 0x01, 0x02, 0x03, 0x04 },
            RowStride = 6400
        });

        await windowSurface.RaisePointerAsync(new ViewPointerEvent(400, 100, 800, 800, ViewScaleMode.Fill));

        var request = Assert.IsType<ViewTapRequest>(Assert.Single(interactions.Requests));
        Assert.Equal(0.5, request.XRatio, 3);
        Assert.Equal(0.125, request.YRatio, 3);
    }

    [Fact]
    public async Task NativeWindowViewRenderer_Forwards_Reconnect_Command()
    {
        var windowSurface = new FakeViewWindowSurface();
        var interactions = new RecordingViewInteractionHandler();
        var renderer = new NativeWindowViewRenderer(new FakeViewWindowSurfaceFactory(windowSurface), interactions.HandleAsync);
        await renderer.InitializeAsync(new ViewDisplayInfo(1600, 900, "h264", "AV_PIX_FMT_BGRA"));

        await windowSurface.RaiseCommandAsync(ViewWindowCommand.Reconnect);

        var request = Assert.IsType<ViewWindowCommandRequest>(Assert.Single(interactions.Requests));
        Assert.Equal(ViewWindowCommand.Reconnect, request.Command);
    }

    [Fact]
    public async Task NativeWindowViewRenderer_Forwards_ToggleRecording_Command()
    {
        var windowSurface = new FakeViewWindowSurface();
        var interactions = new RecordingViewInteractionHandler();
        var renderer = new NativeWindowViewRenderer(new FakeViewWindowSurfaceFactory(windowSurface), interactions.HandleAsync);
        await renderer.InitializeAsync(new ViewDisplayInfo(1600, 900, "h264", "AV_PIX_FMT_BGRA"));

        await windowSurface.RaiseCommandAsync(ViewWindowCommand.ToggleRecording);

        var request = Assert.IsType<ViewWindowCommandRequest>(Assert.Single(interactions.Requests));
        Assert.Equal(ViewWindowCommand.ToggleRecording, request.Command);
    }

    [Fact]
    public async Task TcpViewShareServer_Broadcasts_Header_And_Packet_To_Observer()
    {
        await using var server = new TcpViewShareServer("127.0.0.1:0");
        var endpoint = await server.StartAsync();
        await server.BeginStreamAsync(new ViewStreamHeader(1, "h264", 1080, 1920, 0));

        var (host, port) = ViewShareEndpointParser.ParseConnect(endpoint);
        using var client = new TcpClient();
        await client.ConnectAsync(host, port);
        await WaitForObserverCountAsync(server, 1);

        await server.PublishPacketAsync(new ViewPacket(ViewPacketType.Diagnostic, 1, 16_000, false, """{"phase":"socket_client_connected"}"""u8.ToArray()));
        await server.PublishPacketAsync(new ViewPacket(ViewPacketType.Frame, 2, 33_000, true, new byte[] { 0x01, 0x02, 0x03 }));

        var reader = new ViewPacketStreamReader();
        var stream = client.GetStream();
        var header = await reader.ReadHeaderAsync(stream);
        await using var packets = reader.ReadPacketsAsync(stream).GetAsyncEnumerator();

        Assert.Equal("h264", header.Codec);
        Assert.Equal(1080, header.Width);
        Assert.True(await packets.MoveNextAsync());
        Assert.Equal(ViewPacketType.Diagnostic, packets.Current.PacketType);
        Assert.Contains("socket_client_connected", System.Text.Encoding.UTF8.GetString(packets.Current.Payload.Span), StringComparison.Ordinal);
        Assert.True(await packets.MoveNextAsync());
        Assert.Equal(ViewPacketType.Frame, packets.Current.PacketType);
        Assert.Equal(new byte[] { 0x01, 0x02, 0x03 }, packets.Current.Payload.ToArray());
    }

    [Fact]
    public async Task TcpViewShareServer_Replays_Bootstrap_Packets_To_Late_Observer()
    {
        await using var server = new TcpViewShareServer("127.0.0.1:0");
        var endpoint = await server.StartAsync();
        await server.BeginStreamAsync(new ViewStreamHeader(1, "h264", 1080, 1920, 0));

        await server.PublishPacketAsync(new ViewPacket(ViewPacketType.Config, 1, 0, false, new byte[] { 0x11, 0x12 }));
        await server.PublishPacketAsync(new ViewPacket(ViewPacketType.Frame, 2, 16_000, false, new byte[] { 0x21 }));
        await server.PublishPacketAsync(new ViewPacket(ViewPacketType.Frame, 3, 33_000, true, new byte[] { 0x31, 0x32, 0x33 }));

        var (host, port) = ViewShareEndpointParser.ParseConnect(endpoint);
        using var client = new TcpClient();
        await client.ConnectAsync(host, port);
        await WaitForObserverCountAsync(server, 1);

        var reader = new ViewPacketStreamReader();
        var stream = client.GetStream();
        var header = await reader.ReadHeaderAsync(stream);
        await using var packets = reader.ReadPacketsAsync(stream).GetAsyncEnumerator();

        Assert.Equal("h264", header.Codec);

        Assert.True(await packets.MoveNextAsync());
        Assert.Equal(ViewPacketType.Config, packets.Current.PacketType);
        Assert.Equal(new byte[] { 0x11, 0x12 }, packets.Current.Payload.ToArray());

        Assert.True(await packets.MoveNextAsync());
        Assert.Equal(ViewPacketType.Frame, packets.Current.PacketType);
        Assert.True(packets.Current.IsKeyFrame);
        Assert.Equal(new byte[] { 0x31, 0x32, 0x33 }, packets.Current.Payload.ToArray());
    }

    [Fact]
    public async Task TcpViewShareServer_Disconnects_Observer_When_Backpressure_Buffer_Is_Full()
    {
        await using var server = new TcpViewShareServer("127.0.0.1:0");
        var endpoint = await server.StartAsync();
        await server.BeginStreamAsync(new ViewStreamHeader(1, "h264", 1080, 1920, 0));

        var (host, port) = ViewShareEndpointParser.ParseConnect(endpoint);
        using var client = new TcpClient();
        await client.ConnectAsync(host, port);
        await WaitForObserverCountAsync(server, 1);

        var payload = new byte[1024 * 1024];
        for (var sequence = 0; sequence < 512 && server.ObserverCount > 0; sequence++)
        {
            await server.PublishPacketAsync(new ViewPacket(ViewPacketType.Frame, sequence, sequence, false, payload));
        }

        await WaitForObserverCountExactlyAsync(server, 0);
    }

    [Fact]
    public async Task NativeWindowViewRenderer_Forwards_Chrome_State_To_Window_Surface()
    {
        var windowSurface = new FakeViewWindowSurface();
        var interactions = new RecordingViewInteractionHandler();
        var renderer = new NativeWindowViewRenderer(new FakeViewWindowSurfaceFactory(windowSurface), interactions.HandleAsync);
        var chrome = new ViewChromeState(
            "device-a",
            [new ViewChromeDevice(1, "device-a", "device", "Primary", true)],
            false,
            false,
            false,
            true,
            true,
            true,
            false);

        await renderer.UpdateChromeAsync(chrome);
        await renderer.InitializeAsync(new ViewDisplayInfo(1600, 900, "h264", "AV_PIX_FMT_BGRA"));

        Assert.Equal(chrome, windowSurface.Chrome);
    }

    [Fact]
    public void ViewChromeLayout_HitTest_Maps_Toolbar_Command_And_Device_Switch()
    {
        var chrome = new ViewChromeState(
            "device-a",
            [
                new ViewChromeDevice(1, "device-a", "device", "Primary", true),
                new ViewChromeDevice(2, "device-b", "device", "Secondary", false)
            ],
            false,
            false,
            false,
            true,
            true,
            true,
            true);

        var commandHit = Assert.IsType<ViewChromeCommandHitTarget>(ViewChromeLayout.HitTest(1280, 720, 20, 20, chrome));
        var rotateHit = Assert.IsType<ViewChromeCommandHitTarget>(ViewChromeLayout.HitTest(1280, 720, 260, 20, chrome));
        var helpHit = Assert.IsType<ViewChromeLocalHitTarget>(ViewChromeLayout.HitTest(1280, 720, 460, 20, chrome));
        var switchHit = Assert.IsType<ViewChromeSwitchDeviceHitTarget>(ViewChromeLayout.HitTest(1280, 720, 140, 692, chrome));

        Assert.Equal(ViewWindowCommand.TakeScreenshot, commandHit.Command);
        Assert.Equal(ViewWindowCommand.Rotate, rotateHit.Command);
        Assert.Equal(ViewChromeLocalAction.ToggleHelpOverlay, helpHit.Action);
        Assert.Equal("device-b", switchHit.DeviceSelector);
    }

    [Fact]
    public void ViewChromeLayout_HitTest_Shows_But_Disables_Unavailable_Devices()
    {
        var chrome = new ViewChromeState(
            "device-a",
            [
                new ViewChromeDevice(1, "device-a", "device", "Primary", true),
                new ViewChromeDevice(2, "device-b", "unauthorized", "Secondary", false)
            ],
            false,
            false,
            false,
            true,
            true,
            true,
            true);

        var unavailableDeviceHit = ViewChromeLayout.HitTest(1280, 720, 140, 692, chrome);
        var unavailableDeviceTooltip = Assert.IsType<ViewChromeTooltip>(ViewChromeLayout.ResolveTooltip(1280, 720, 140, 692, chrome, ViewScaleMode.Fit, false));

        Assert.Null(unavailableDeviceHit);
        Assert.Contains("UNAUTH", unavailableDeviceTooltip.Text, StringComparison.Ordinal);
        Assert.Contains("device-b", unavailableDeviceTooltip.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void ViewChromeLayout_ResolveTooltip_Maps_Command_Button_Labels()
    {
        var idleChrome = new ViewChromeState(
            "device-a",
            [new ViewChromeDevice(1, "device-a", "device", "Primary", true)],
            false,
            false,
            false,
            true,
            true,
            true,
            false);
        var recordingChrome = idleChrome with { IsRecording = true };

        var screenshotTooltip = Assert.IsType<ViewChromeTooltip>(ViewChromeLayout.ResolveTooltip(1280, 720, 20, 20, idleChrome, ViewScaleMode.Fit, false));
        var recordTooltip = Assert.IsType<ViewChromeTooltip>(ViewChromeLayout.ResolveTooltip(1280, 720, 60, 20, idleChrome, ViewScaleMode.Fit, false));
        var activeRecordTooltip = Assert.IsType<ViewChromeTooltip>(ViewChromeLayout.ResolveTooltip(1280, 720, 60, 20, recordingChrome, ViewScaleMode.Fit, false));
        var backTooltip = Assert.IsType<ViewChromeTooltip>(ViewChromeLayout.ResolveTooltip(1280, 720, 140, 20, idleChrome, ViewScaleMode.Fit, false));
        var homeTooltip = Assert.IsType<ViewChromeTooltip>(ViewChromeLayout.ResolveTooltip(1280, 720, 180, 20, idleChrome, ViewScaleMode.Fit, false));
        var rotateTooltip = Assert.IsType<ViewChromeTooltip>(ViewChromeLayout.ResolveTooltip(1280, 720, 260, 20, idleChrome, ViewScaleMode.Fit, false));
        var openArtifactsTooltip = Assert.IsType<ViewChromeTooltip>(ViewChromeLayout.ResolveTooltip(1280, 720, 340, 20, idleChrome, ViewScaleMode.Fit, false));
        var scaleTooltip = Assert.IsType<ViewChromeTooltip>(ViewChromeLayout.ResolveTooltip(1280, 720, 380, 20, idleChrome, ViewScaleMode.Fit, false));
        var fullscreenTooltip = Assert.IsType<ViewChromeTooltip>(ViewChromeLayout.ResolveTooltip(1280, 720, 420, 20, idleChrome, ViewScaleMode.Fit, true));
        var helpTooltip = Assert.IsType<ViewChromeTooltip>(ViewChromeLayout.ResolveTooltip(1280, 720, 460, 20, idleChrome, ViewScaleMode.Fit, false));

        Assert.Equal("Screenshot F12", screenshotTooltip.Text);
        Assert.Equal("Start Recording F9", recordTooltip.Text);
        Assert.Equal("Stop Recording F9", activeRecordTooltip.Text);
        Assert.Equal("Back F1", backTooltip.Text);
        Assert.Equal("Home F2", homeTooltip.Text);
        Assert.Equal("Rotate F4", rotateTooltip.Text);
        Assert.Equal("Open Artifacts F7", openArtifactsTooltip.Text);
        Assert.Equal("Fill F8", scaleTooltip.Text);
        Assert.Equal("Windowed F11", fullscreenTooltip.Text);
        Assert.Equal("Help F10", helpTooltip.Text);
    }

    [Fact]
    public void ViewChromeLayout_ResolveTooltip_Describes_Share_Badge()
    {
        var chrome = new ViewChromeState(
            "device-a",
            [new ViewChromeDevice(1, "device-a", "device", "Primary", true)],
            false,
            false,
            false,
            true,
            true,
            true,
            false,
            "127.0.0.1:4040",
            3);

        var tooltip = Assert.IsType<ViewChromeTooltip>(ViewChromeLayout.ResolveTooltip(1280, 720, 1230, 20, chrome, ViewScaleMode.Fit, false));

        Assert.Equal("Share 3 observers 127.0.0.1:4040", tooltip.Text);
    }

    [Fact]
    public void Sdl3ViewWindowSurface_TryParseRemotePullPath_Accepts_Device_Prefixes()
    {
        Assert.True(Sdl3ViewWindowSurface.TryParseRemotePullPath("device:/sdcard/Download/report.txt", out var devicePath));
        Assert.True(Sdl3ViewWindowSurface.TryParseRemotePullPath("adb:/sdcard/Pictures/capture.png", out var adbPath));
        Assert.False(Sdl3ViewWindowSurface.TryParseRemotePullPath("C:/tmp/report.txt", out _));

        Assert.Equal("/sdcard/Download/report.txt", devicePath);
        Assert.Equal("/sdcard/Pictures/capture.png", adbPath);
    }

    [Fact]
    public void Sdl3ViewWindowSurface_ResolveInitialWindowSize_FitsWithin_Usable_Display_Bounds()
    {
        var size = Sdl3ViewWindowSurface.ResolveInitialWindowSize(1920, 1080, 1920, 1040);

        Assert.Equal((1664, 936), size);
    }

    [Fact]
    public void Sdl3ViewWindowSurface_ResolveInitialWindowSize_Preserves_Size_When_Already_Fits()
    {
        var size = Sdl3ViewWindowSurface.ResolveInitialWindowSize(1280, 720, 2560, 1440);

        Assert.Equal((1280, 720), size);
    }

    private static async Task<List<ViewPacket>> ReadAllAsync(IAsyncEnumerable<ViewPacket> packets)
    {
        var result = new List<ViewPacket>();
        await foreach (var packet in packets)
        {
            result.Add(packet);
        }

        return result;
    }

    private static async IAsyncEnumerable<ViewPacket> GetPackets(params ViewPacket[] packets)
    {
        foreach (var packet in packets)
        {
            yield return packet;
            await Task.Yield();
        }
    }

    private static async Task WaitForObserverCountAsync(TcpViewShareServer server, int expectedCount)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!timeout.IsCancellationRequested)
        {
            if (server.ObserverCount >= expectedCount)
            {
                return;
            }

            await Task.Delay(20);
        }

        throw new InvalidOperationException(
            $"Timed out waiting for {expectedCount} share observer connections. Current observer count: {server.ObserverCount}.");
    }

    private static async Task WaitForObserverCountExactlyAsync(TcpViewShareServer server, int expectedCount)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!timeout.IsCancellationRequested)
        {
            if (server.ObserverCount == expectedCount)
            {
                return;
            }

            await Task.Delay(20);
        }

        throw new InvalidOperationException(
            $"Timed out waiting for {expectedCount} share observer connections. Current observer count: {server.ObserverCount}.");
    }
}

internal sealed class ViewPacketStreamHarness
{
    private readonly MemoryStream _stream = new();

    public ViewPacketStreamHarness WriteHeader(string codec, int width, int height, ushort flags = 0)
    {
        var buffer = new byte[ViewPacketStreamReader.StreamHeaderSize];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0, 4), ViewPacketStreamReader.Magic);
        buffer[4] = ViewPacketStreamReader.CurrentProtocolVersion;
        buffer[5] = string.Equals(codec, "h265", StringComparison.OrdinalIgnoreCase) ? (byte)2 : (byte)1;
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(6, 2), flags);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(8, 4), width);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(12, 4), height);
        _stream.Write(buffer, 0, buffer.Length);
        return this;
    }

    public ViewPacketStreamHarness WritePacket(ViewPacketType packetType, long sequence, long ptsUs, bool isKeyFrame, byte[] payload)
    {
        var header = new byte[ViewPacketStreamReader.PacketHeaderSize];
        header[0] = (byte)packetType;
        header[1] = isKeyFrame ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(4, 8), sequence);
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(12, 8), ptsUs);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(20, 4), payload.Length);
        _stream.Write(header, 0, header.Length);
        if (payload.Length > 0)
        {
            _stream.Write(payload, 0, payload.Length);
        }

        return this;
    }

    public MemoryStream Build()
    {
        _stream.Position = 0;
        return _stream;
    }
}

internal sealed class FakeAndroidViewHelperPackageLocator(AndroidViewHelperPackage package) : IAndroidViewHelperPackageLocator
{
    public AndroidViewHelperPackage Resolve() => package;
}

internal sealed class FakeViewWindowSurfaceFactory(FakeViewWindowSurface windowSurface) : IViewWindowSurfaceFactory
{
    public IViewWindowSurface Create() => windowSurface;
}

internal sealed class FakeViewWindowSurface : IViewWindowSurface
{
    private Func<ViewPointerEvent, Task>? _pointerHandler;
    private Func<ViewInteractionRequest, Task>? _interactionHandler;

    public string? Title { get; private set; }

    public ViewDisplayInfo? DisplayInfo { get; private set; }

    public List<ViewFrame> PresentedFrames { get; } = [];

    public ViewStats? Stats { get; private set; }

    public ViewChromeState? Chrome { get; private set; }

    public bool Disposed { get; private set; }

    public Task InitializeAsync(
        string title,
        ViewDisplayInfo displayInfo,
        Func<ViewPointerEvent, Task> pointerHandler,
        Func<ViewInteractionRequest, Task>? interactionHandler = null,
        ViewWindowOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        Title = title;
        DisplayInfo = displayInfo;
        Options = options;
        _pointerHandler = pointerHandler;
        _interactionHandler = interactionHandler;
        return Task.CompletedTask;
    }

    public Task PresentAsync(ViewFrame frame, CancellationToken cancellationToken = default)
    {
        PresentedFrames.Add(frame);
        return Task.CompletedTask;
    }

    public Task UpdateStatsAsync(ViewStats stats, CancellationToken cancellationToken = default)
    {
        Stats = stats;
        return Task.CompletedTask;
    }

    public Task UpdateChromeAsync(ViewChromeState chrome, CancellationToken cancellationToken = default)
    {
        Chrome = chrome;
        return Task.CompletedTask;
    }

    public Task WaitForCloseAsync(CancellationToken cancellationToken = default) => Task.Delay(Timeout.Infinite, cancellationToken);

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }

    public Task RaisePointerAsync(ViewPointerEvent pointerEvent) => (_pointerHandler ?? throw new InvalidOperationException("Pointer handler was not initialized."))(pointerEvent);

    public Task RaiseCommandAsync(ViewWindowCommand command) => (_interactionHandler ?? throw new InvalidOperationException("Interaction handler was not initialized."))(new ViewWindowCommandRequest(command));

    public ViewWindowOptions? Options { get; private set; }
}

internal sealed class FakeLibavNativeLibraryBinder : ILibavNativeLibraryBinder
{
    private readonly HashSet<string?> _successfulRoots = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string?> _presentRoots = new(StringComparer.OrdinalIgnoreCase);
    private bool _poisoned;

    public List<string?> AttemptedRoots { get; } = [];

    /// <summary>
    /// Models FFmpeg.AutoGen 9: once a bind fails, every later bind in the process throws
    /// <see cref="NotSupportedException"/>, whatever root it is given.
    /// </summary>
    public bool PoisonAfterFirstFailure { get; init; }

    public IReadOnlyList<string> RequiredLibraries { get; } = ["avutil-61.dll", "swresample-7.dll", "avcodec-63.dll", "swscale-10.dll"];

    /// <summary>The root holds the libraries and binds.</summary>
    public void SucceedFor(string? rootPath)
    {
        _successfulRoots.Add(rootPath);
        _presentRoots.Add(rootPath);
    }

    /// <summary>The root holds the library files, but binding them fails.</summary>
    public void PresentButBrokenFor(string rootPath) => _presentRoots.Add(rootPath);

    public IReadOnlyList<string> GetMissingLibraries(string rootPath) =>
        _presentRoots.Contains(rootPath) ? [] : RequiredLibraries;

    public void Bind(string? rootPath)
    {
        AttemptedRoots.Add(rootPath);
        if (_poisoned)
        {
            throw new NotSupportedException("Specified method is not supported.");
        }

        if (_successfulRoots.Contains(rootPath))
        {
            return;
        }

        _poisoned = PoisonAfterFirstFailure;
        throw new DllNotFoundException($"Missing native libraries for '{rootPath ?? "<process-path>"}'.");
    }
}

internal sealed class FakeLibavVideoDecoderFactory(FakeLibavVideoDecoder decoder) : ILibavVideoDecoderFactory
{
    public ILibavVideoDecoder Create(ViewConnectionInfo connectionInfo) => decoder;
}

internal sealed class FakeLibavVideoDecoder : ILibavVideoDecoder
{
    private readonly Queue<IReadOnlyList<ViewFrame>> _decodedFrames = new();
    private readonly Queue<IReadOnlyList<ViewFrame>> _flushedFrames = new();

    public List<ViewPacket> DecodedPackets { get; } = [];

    public int FlushCount { get; private set; }

    public int ResetCount { get; private set; }

    public void EnqueueDecodedFrames(IReadOnlyList<ViewFrame> frames) => _decodedFrames.Enqueue(frames);

    public void EnqueueFlushedFrames(IReadOnlyList<ViewFrame> frames) => _flushedFrames.Enqueue(frames);

    public IReadOnlyList<ViewFrame> Decode(ViewPacket packet)
    {
        DecodedPackets.Add(packet);
        return _decodedFrames.Count > 0 ? _decodedFrames.Dequeue() : [];
    }

    public IReadOnlyList<ViewFrame> Flush()
    {
        FlushCount++;
        return _flushedFrames.Count > 0 ? _flushedFrames.Dequeue() : [];
    }

    public void Reset() => ResetCount++;

    public void Dispose()
    {
    }
}

internal sealed class FakeViewRenderer : IViewRenderer
{
    public ViewDisplayInfo? DisplayInfo { get; private set; }

    public List<ViewFrame> PresentedFrames { get; } = [];

    public List<ViewStats> StatsUpdates { get; } = [];

    public ViewChromeState? Chrome { get; private set; }

    public Task InitializeAsync(ViewDisplayInfo displayInfo, CancellationToken cancellationToken = default)
    {
        DisplayInfo = displayInfo;
        return Task.CompletedTask;
    }

    public Task PresentAsync(ViewFrame frame, CancellationToken cancellationToken = default)
    {
        PresentedFrames.Add(frame);
        return Task.CompletedTask;
    }

    public Task UpdateStatsAsync(ViewStats stats, CancellationToken cancellationToken = default)
    {
        StatsUpdates.Add(stats);
        return Task.CompletedTask;
    }

    public Task UpdateChromeAsync(ViewChromeState chrome, CancellationToken cancellationToken = default)
    {
        Chrome = chrome;
        return Task.CompletedTask;
    }

    public Task WaitForCloseAsync(CancellationToken cancellationToken = default) => Task.Delay(Timeout.Infinite, cancellationToken);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class RecordingViewInteractionHandler
{
    public List<ViewInteractionRequest> Requests { get; } = [];

    public Task HandleAsync(ViewInteractionRequest request)
    {
        Requests.Add(request);
        return Task.CompletedTask;
    }
}
