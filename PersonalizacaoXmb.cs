namespace PS3Backup;

internal static class PersonalizacaoXmb
{
    public const string Flash = "/dev_flash/vsh/resource/explore/xmb/";
    public const string DestinoFlash = "/dev_blind/vsh/resource/explore/xmb/";
    public const string Xmlhost = "/dev_hdd0/xmlhost/";
    public const string Menu = Xmlhost + "custom_menu.xml";
    public const string PastaFlash = "dev_flash-xmb";
    public const string PastaXmlhost = "dev_hdd0-xmlhost";

    public static string PrepararPasta(string raiz, string categoria, string nome)
    {
        // Valide cada nível antes de criar a pasta seguinte dentro dele.
        var pasta = Directory.CreateDirectory(Path.Combine(raiz, categoria)).FullName;
        HistoricoSave.ExigirPastaNormal(pasta);
        var destino = Directory.CreateDirectory(Path.Combine(pasta, nome)).FullName;
        HistoricoSave.ExigirPastaNormal(destino);
        return destino;
    }

    // O mesmo menu faz parte do xmlhost completo e da cópia avulsa da XMB.
    // Repare a segunda cópia inclusive quando o índice dispensou o download.
    public static async Task CopiarMenuAsync(string origem, string pasta, CancellationToken token)
    {
        var destino = Path.Combine(pasta, "custom_menu.xml");
        var anterior = new FileInfo(destino);
        if (anterior.Exists && anterior.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException($"Link local inesperado em {destino}.");

        if (anterior.Exists && anterior.Length == new FileInfo(origem).Length &&
            await IndiceBackup.CalcularHashAsync(origem, token) == await IndiceBackup.CalcularHashAsync(destino, token))
            return;

        var temporario = Path.Combine(pasta, $"{Guid.NewGuid():N}.tmp");
        try
        {
            token.ThrowIfCancellationRequested();
            File.Copy(origem, temporario);
            token.ThrowIfCancellationRequested();
            File.Move(temporario, destino, overwrite: true);
            Console.WriteLine($"[XMB] Cópia local do menu atualizada em {destino}");
        }
        finally
        {
            File.Delete(temporario);
        }
    }
}
