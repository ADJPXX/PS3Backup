namespace PS3Backup;

internal sealed class ResumoBackup
{
    public int Arquivos { get; private set; }
    private readonly HashSet<Uri> _inalterados = [];
    private readonly HashSet<Uri> _baixados = [];
    public int Inalterados => _inalterados.Count;
    public int VersoesSalvas { get; private set; }
    public int EmQuarentena { get; private set; }
    public int NovasQuarentenas { get; private set; }
    public int Rejeitadas { get; private set; }
    public long Bytes { get; private set; }
    public int Falhas { get; private set; }

    public void RegistrarInalterado(Uri url)
    {
        if (!_baixados.Contains(url))
            _inalterados.Add(url);
    }

    public void RegistrarVersao() => VersoesSalvas++;

    public void RegistrarQuarentena(string caminho, bool nova)
    {
        EmQuarentena++;
        if (nova)
            NovasQuarentenas++;
        Console.WriteLine($"[AVISO] [Save] Cópia em quarentena em {caminho}. Consulte DIAGNOSTICO.txt.");
    }

    public void RegistrarRejeicao(string jogo, string motivo)
    {
        Rejeitadas++;
        RegistrarFalha("Save", $"{jogo} | Atualização rejeitada. {motivo} Histórico preservado.");
    }

    public void RegistrarDownload(Uri url, long bytes)
    {
        // Um arquivo inicialmente inalterado pode mudar até a conferência final.
        _inalterados.Remove(url);
        _baixados.Add(url);
        Arquivos++;
        Bytes += bytes;
    }

    public void RegistrarFalha(string contexto, string mensagem, bool aviso = false)
    {
        Falhas++;
        Console.Error.WriteLine($"[{(aviso ? "AVISO" : "ERRO")}] [{contexto}] {mensagem}");
    }
}
