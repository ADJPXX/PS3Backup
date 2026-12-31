namespace PS3Backup;

internal enum SituacaoSave { Inalterado, Vazio, Preservado, Quarentena, JaIsolado, Rejeitado }

internal sealed record ResultadoSave(SituacaoSave Situacao, string Motivo, string? DestinoRelativo = null);

internal sealed class ResumoBackup
{
    private sealed record Destaque(DateTime Hora, string Etapa, string Situacao, string Item, string Motivo,
        string? Alerta = null, bool AlertaDeSave = false);

    private readonly List<Destaque> _destaques = [];
    public EstadoMonitoramento Monitoramento { get; set; } = EstadoMonitoramento.Indisponivel;
    public string Etapa { get; private set; } = "Inicial";
    public void IniciarConferencia() => Etapa = "Conferência";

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

    public void RegistrarSave(string perfil, string raiz, string pasta, ResultadoSave resultado)
    {
        var jogo = Path.GetRelativePath(raiz, pasta);
        var destino = resultado.DestinoRelativo == null ? null : Path.Combine(pasta, resultado.DestinoRelativo);
        var situacao = resultado.Situacao;
        var status = situacao switch
        {
            SituacaoSave.Preservado => "CÓPIA PRESERVADA",
            SituacaoSave.Quarentena => "NOVA QUARENTENA",
            SituacaoSave.JaIsolado => "JÁ EM QUARENTENA",
            SituacaoSave.Rejeitado => "REJEITADA",
            SituacaoSave.Vazio => "PASTA VAZIA",
            _ => "INALTERADO"
        };
        switch (situacao)
        {
            case SituacaoSave.Preservado:
                VersoesSalvas++;
                break;
            case SituacaoSave.Quarentena:
                NovasQuarentenas++;
                EmQuarentena++;
                break;
            case SituacaoSave.JaIsolado:
                EmQuarentena++;
                break;
            case SituacaoSave.Rejeitado:
                Rejeitadas++;
                Falhas++;
                break;
        }

        var item = $"{jogo} | Perfil {perfil}";
        var detalhe = resultado.Motivo;
        if (destino != null)
            detalhe += $" | Destino {destino}";
        if (situacao is SituacaoSave.Quarentena or SituacaoSave.JaIsolado)
            detalhe += " | Consulte DIAGNOSTICO.txt";
        if (situacao is not (SituacaoSave.Inalterado or SituacaoSave.Vazio))
        {
            bool alertar = situacao is SituacaoSave.Quarentena or SituacaoSave.Rejeitado;
            _destaques.Add(new(DateTime.Now, Etapa, status, item, detalhe,
                alertar ? resultado.Motivo : null, alertar));
        }

        var saida = situacao == SituacaoSave.Rejeitado ? Console.Error : Console.Out;
        saida.WriteLine($"[{Etapa}] [Save] [{status}] {item} | {detalhe}");
    }

    public void RegistrarDownload(Uri url, long bytes)
    {
        // Um arquivo inicialmente inalterado pode mudar até a conferência final.
        _inalterados.Remove(url);
        _baixados.Add(url);
        Arquivos++;
        Bytes += bytes;
    }

    public void RegistrarFalha(string contexto, string mensagem, bool aviso = false, string? item = null)
    {
        Falhas++;
        var situacao = aviso ? "AVISO" : "FALHA";
        var origem = item == null ? contexto : $"{contexto} | {item}";
        _destaques.Add(new(DateTime.Now, Etapa, situacao, origem, mensagem, item != null && !aviso ? mensagem : null));
        Console.Error.WriteLine($"[{Etapa}] [{situacao}] [{origem}] {mensagem}");
    }

    public void ExibirDestaques()
    {
        if (_destaques.Count == 0)
            return;

        Console.WriteLine("[DESTAQUES] Eventos do ciclo por ordem de ocorrência");
        foreach (var evento in _destaques)
            Console.WriteLine($"  Ocorrência às {evento.Hora:HH:mm:ss.fff} [{evento.Etapa}] [{evento.Situacao}] {evento.Item} | {evento.Motivo}");
    }

    public (string Titulo, string Texto)? CriarAviso(bool comRegistro)
    {
        // Não avisa a cada ciclo offline, nem repete avisos de quarentenas conhecidas.
        var avisos = _destaques.Where(d => d.Alerta != null).ToList();
        if (avisos.Count == 0)
            return null;

        var principal = avisos.FirstOrDefault(d => d.AlertaDeSave) ?? avisos[0];
        var titulo = $"PS3Backup | {principal.Situacao} às {principal.Hora:HH:mm:ss}";
        var rodape = avisos.Count > 1 ? $"Mais {avisos.Count - 1} ocorrência(s). " : "";
        rodape += comRegistro ? "Clique para abrir o registro." : "Registro indisponível.";
        var item = principal.Item.ReplaceLineEndings(" ");
        if (item.Length > 100)
            item = "…" + item[^99..];
        var texto = $"{item} | {principal.Etapa}\n{principal.Alerta!.ReplaceLineEndings(" ")}";
        int limite = 250 - rodape.Length;
        if (texto.Length > limite)
            texto = texto[..(limite - 1)] + "…";
        return (titulo, $"{texto}\n{rodape}");
    }
}
