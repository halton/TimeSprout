using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using TimeSprout.Models;

namespace TimeSprout.Core;

public static class ScreenCapturer
{
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;
    private const int WTS_ACTIVE = 0;
    private const int WTSConnectState = 8;

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSQuerySessionInformation(
        IntPtr hServer,
        uint sessionId,
        int wtsInfoClass,
        out IntPtr ppBuffer,
        out int pBytesReturned);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);

    public static bool IsTargetMonitoredUser(string? activeUserSid, PolicyConfig policy)
    {
        if (string.IsNullOrWhiteSpace(activeUserSid)) return false;
        if (policy.TargetUsers is null || policy.TargetUsers.Count == 0) return false;
        return policy.TargetUsers.Contains(activeUserSid, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Runs inside the target interactive desktop session (`--capture-helper &lt;filePath&gt;`).
    /// </summary>
    public static int CaptureInteractiveDesktopToFile(string outputPath, int maxWidth = 1600, long jpegQuality = 75L)
    {
        try
        {
            // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = -4
            try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }

            var (jpegBytes, _, _) = CaptureCurrentSessionJpegBytes(maxWidth, jpegQuality);
            File.WriteAllBytes(outputPath, jpegBytes);
            return 0;
        }
        catch
        {
            return 1;
        }
    }

    public static (byte[] JpegBytes, int Width, int Height) CaptureCurrentSessionJpegBytes(int maxWidth = 1600, long jpegQuality = 75L)
    {
        try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }

        int left = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int top = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int width = GetSystemMetrics(SM_CXVIRTUALSCREEN);
        int height = GetSystemMetrics(SM_CYVIRTUALSCREEN);

        if (width <= 0 || height <= 0)
        {
            var bounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
            left = bounds.Left;
            top = bounds.Top;
            width = Math.Max(1, bounds.Width);
            height = Math.Max(1, bounds.Height);
        }

        using var rawBmp = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(rawBmp))
        {
            g.CopyFromScreen(left, top, 0, 0, new Size(width, height), CopyPixelOperation.SourceCopy);
        }

        int outW = width;
        int outH = height;
        Bitmap targetBmp = rawBmp;
        Bitmap? scaledBmp = null;

        try
        {
            if (width > maxWidth && maxWidth > 100)
            {
                outW = maxWidth;
                outH = Math.Max(1, (int)Math.Round(height * (maxWidth / (double)width)));
                scaledBmp = new Bitmap(outW, outH, PixelFormat.Format24bppRgb);
                using var sg = Graphics.FromImage(scaledBmp);
                sg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                sg.CompositingQuality = CompositingQuality.HighQuality;
                sg.SmoothingMode = SmoothingMode.HighQuality;
                sg.DrawImage(rawBmp, 0, 0, outW, outH);
                targetBmp = scaledBmp;
            }

            using var ms = new MemoryStream();
            var jpegEncoder = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
            if (jpegEncoder is not null)
            {
                using var encParams = new EncoderParameters(1);
                encParams.Param[0] = new EncoderParameter(Encoder.Quality, jpegQuality);
                targetBmp.Save(ms, jpegEncoder, encParams);
            }
            else
            {
                targetBmp.Save(ms, ImageFormat.Jpeg);
            }

            return (ms.ToArray(), outW, outH);
        }
        finally
        {
            scaledBmp?.Dispose();
        }
    }

    public static ScreenshotPayload CaptureMonitoredSessionSnapshot(
        string deviceId,
        PolicyConfig policy,
        Dictionary<string, string>? sidToUserName = null)
    {
        var result = new ScreenshotPayload
        {
            DeviceId = deviceId,
            CapturedAtUtc = DateTimeOffset.UtcNow.ToString("O"),
            LocalTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
        };

        uint consoleSessionId = WTSGetActiveConsoleSessionId();
        if (consoleSessionId == 0xFFFFFFFF || !IsSessionConnectedActive(consoleSessionId))
        {
            result.Ok = false;
            result.StatusMessage = "当前电脑暂无活跃桌面会话（可能处于锁屏、睡眠或无人登录状态）";
            return result;
        }

        try
        {
            string? activeSid = GetActiveSessionOwnerSid((int)consoleSessionId);
            if (string.IsNullOrEmpty(activeSid))
            {
                result.Ok = false;
                result.StatusMessage = "当前桌面尚未进入用户界面";
                return result;
            }

            string userLabel = sidToUserName is not null && sidToUserName.TryGetValue(activeSid, out var name)
                ? name
                : activeSid;

            result.UserSid = activeSid;
            result.UserName = userLabel;

            // Strict privacy boundary: ONLY capture if the active console user is in policy.TargetUsers
            if (!IsTargetMonitoredUser(activeSid, policy))
            {
                result.Ok = false;
                result.StatusMessage = $"隐私保护：当前正在使用电脑的账户「{userLabel}」不在受监管名单中，已自动拒绝截屏";
                return result;
            }

            byte[] jpegBytes;
            int outW = 0, outH = 0;

            if (Process.GetCurrentProcess().SessionId == (int)consoleSessionId)
            {
                (jpegBytes, outW, outH) = CaptureCurrentSessionJpegBytes();
            }
            else
            {
                jpegBytes = CaptureViaInteractiveTask(activeSid, out outW, out outH);
            }

            result.Ok = true;
            result.Width = outW;
            result.Height = outH;
            result.StatusMessage = $"已获取受监管账户「{userLabel}」当前桌面画面 ({outW}×{outH})";
            result.ImageDataUrl = "data:image/jpeg;base64," + Convert.ToBase64String(jpegBytes);
            StateStore.AppendLog($"远程画面查看完成: 受监管账户={userLabel} 分辨率={outW}x{outH}");
            return result;
        }
        catch (Exception ex)
        {
            result.Ok = false;
            result.StatusMessage = $"画面获取异常：{ex.Message}";
            StateStore.AppendLog($"远程画面获取失败: {ex.Message}");
            return result;
        }
    }

    private static string? GetActiveSessionOwnerSid(int sessionId)
    {
        foreach (var p in Process.GetProcessesByName("explorer"))
        {
            using (p)
            {
                try
                {
                    if (p.SessionId == sessionId)
                    {
                        return ProcessNative.GetProcessOwnerSid(p.Id);
                    }
                }
                catch { }
            }
        }
        return null;
    }

    private static byte[] CaptureViaInteractiveTask(string userSid, out int width, out int height)
    {
        width = 0;
        height = 0;
        string tempFile = Path.Combine(StateStore.BaseDir, $"cap_{Guid.NewGuid():N}.jpg");
        const string helperTask = "TimeSprout-ScreenCheck";

        try
        {
            File.WriteAllBytes(tempFile, Array.Empty<byte>());
            var fi = new FileInfo(tempFile);
            var fSec = fi.GetAccessControl();
            fSec.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(userSid),
                FileSystemRights.Modify,
                AccessControlType.Allow));
            fi.SetAccessControl(fSec);

            string exePath = Environment.ProcessPath ?? Path.Combine(StateStore.BaseDir, "TimeSprout.exe");
            string taskCmd = $"\\\"{exePath}\\\" --capture-helper \\\"{tempFile}\\\"";
            RunShortCmd("schtasks.exe", $"/Create /TN \"{helperTask}\" /TR \"{taskCmd}\" /SC ONCE /ST 00:00 /RU \"BUILTIN\\Users\" /IT /F");
            RunShortCmd("schtasks.exe", $"/Run /TN \"{helperTask}\"");

            for (int i = 0; i < 20; i++)
            {
                Thread.Sleep(350);
                if (File.Exists(tempFile) && new FileInfo(tempFile).Length > 512)
                {
                    break;
                }
            }

            byte[] bytes = File.ReadAllBytes(tempFile);
            if (bytes.Length == 0)
            {
                throw new InvalidOperationException("桌面当前可能处于锁屏界面，暂无画面");
            }

            try
            {
                using var ms = new MemoryStream(bytes);
                using var img = Image.FromStream(ms);
                width = img.Width;
                height = img.Height;
            }
            catch { }

            return bytes;
        }
        finally
        {
            RunShortCmd("schtasks.exe", $"/Delete /TN \"{helperTask}\" /F");
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }

    private static void RunShortCmd(string exe, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                CreateNoWindow = true,
                UseShellExecute = false
            });
            p?.WaitForExit(4000);
        }
        catch { }
    }

    private static bool IsSessionConnectedActive(uint sessionId)
    {
        IntPtr buf = IntPtr.Zero;
        try
        {
            if (!WTSQuerySessionInformation(IntPtr.Zero, sessionId, WTSConnectState, out buf, out int bytes) || buf == IntPtr.Zero || bytes < 4)
            {
                return false;
            }
            int state = Marshal.ReadInt32(buf);
            return state == WTS_ACTIVE;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (buf != IntPtr.Zero) WTSFreeMemory(buf);
        }
    }
}
