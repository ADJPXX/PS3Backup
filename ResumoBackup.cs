namespace PS3Backup;

internal sealed class ResumoBackup
{
    public int Arquivos { get; private set; }
    public int Inalterados { get; private set; }
    public int VersoesSalvas { get; private set; }
    public long Bytes { get; private set; }
    public int Falhas { get; private set; }

    public void RegistrarInalterado() => Inalterados++;

    public void RegistrarVersao() => VersoesSalvas++;

    public void RegistrarDownload(long bytes)
    {
        Arquivos++;
        Bytes += bytes;
    }

    public void RegistrarFalha(string contexto, string mensagem, bool aviso = false)
    {
        Falhas++;
        Console.Error.WriteLine($"[{(aviso ? "AVISO" : "ERRO")}] [{contexto}] {mensagem}");
    }
}
