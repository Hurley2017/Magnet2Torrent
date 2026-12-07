namespace MyTorrent.Desktop.Platform;

public static class PlatformIntegrationFactory
{
    public static IPlatformIntegration Create()
    {
        if (OperatingSystem.IsMacOS())
            return new MacPlatformIntegration();
        if (OperatingSystem.IsWindows())
            return new WindowsPlatformIntegration();
        return new LinuxPlatformIntegration();
    }
}
