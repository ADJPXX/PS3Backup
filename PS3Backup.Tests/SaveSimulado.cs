namespace PS3Backup.Tests;

internal static class SaveSimulado
{
    public static byte[] Sfo() =>
    [
        0, 80, 83, 70, 1, 1, 0, 0, 36, 0, 0, 0, 44, 0, 0, 0, 1, 0, 0, 0,
        0, 0, 4, 2, 4, 0, 0, 0, 4, 0, 0, 0, 0, 0, 0, 0,
        84, 73, 84, 76, 69, 0, 0, 0, 65, 66, 67, 0
    ];

    public static byte[] Pfd()
    {
        var pfd = new byte[32768];
        "PFDB"u8.CopyTo(pfd.AsSpan(4));
        pfd[15] = 4;
        pfd[32] = 1;
        return pfd;
    }
}
