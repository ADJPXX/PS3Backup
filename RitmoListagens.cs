namespace PS3Backup;

// Somente para listagens sequenciais. O tempo local de parsing e verificação
// de hashes já conta como descanso desde a última resposta do webMAN.
internal sealed class RitmoListagens(int intervaloNormalMs)
{
    private const int TamanhoJanela = 6;
    private readonly Queue<TimeSpan> _janela = new(TamanhoJanela);
    private readonly TimeSpan _normal = TimeSpan.FromMilliseconds(intervaloNormalMs);
    private TimeSpan _pausa = TimeSpan.FromMilliseconds(intervaloNormalMs);
    private int _rapidas;
    private int _estaveis;
    private int _ate100Ms;
    private bool _incremental;
    public int ConfirmacoesRestantes { get; private set; }
    public bool ConfirmandoConexao => ConfirmacoesRestantes > 0;

    public void IniciarIncremental() => _incremental = true;

    public void RegistrarResposta(TimeSpan duracao, bool conexaoInicial = false)
    {
        if (_normal == TimeSpan.Zero)
            return;
        if (!_incremental)
        {
            // A primeira cópia e os ciclos que já baixaram arquivos também
            // precisam respeitar a pausa de segurança diante de lentidão.
            if (duracao >= TimeSpan.FromMilliseconds(500))
                Recuar();
            return;
        }

        // A primeira consulta inclui a abertura da conexão. Só as próximas
        // listagens já previstas podem confirmar que o atraso foi isolado.
        if (ConfirmandoConexao)
        {
            if (duracao > TimeSpan.FromMilliseconds(100))
                Recuar();
            else if (--ConfirmacoesRestantes == 0)
                _pausa = _normal; // Recomeça o aquecimento com os contadores zerados.
            return;
        }

        if (duracao >= TimeSpan.FromMilliseconds(500))
        {
            if (conexaoInicial && duracao < TimeSpan.FromMilliseconds(1500))
            {
                ConfirmacoesRestantes = 3;
                _pausa = TimeSpan.FromSeconds(3);
            }
            else
                Recuar();
            return;
        }

        // Mantém o primeiro descanso completo. Para chegar a uma consulta
        // por segundo, exige duas respostas estáveis ou três rápidas.
        _rapidas = duracao <= TimeSpan.FromMilliseconds(180) ? _rapidas + 1 : 0;
        _estaveis = duracao <= TimeSpan.FromMilliseconds(120) ? _estaveis + 1 : 0;
        _ate100Ms = duracao <= TimeSpan.FromMilliseconds(100) ? _ate100Ms + 1 : 0;
        var media = AtualizarJanela(duracao);
        if (_estaveis < 2 && _rapidas < 3)
        {
            _pausa = _normal;
            return;
        }

        // Após uma oscilação, só antecipa a retomada com histórico suficiente.
        // A última resposta continua impondo um limite imediato ao ritmo.
        bool retomar = _estaveis >= TamanhoJanela && _ate100Ms > 0 && media <= TimeSpan.FromMilliseconds(100);
        bool intermediario = _estaveis > 0 && media <= TimeSpan.FromMilliseconds(120);
        // Um pico pequeno e isolado não exige reiniciar todas as etapas.
        bool recuperacaoParcial = _ate100Ms >= 3 && _estaveis < TamanhoJanela &&
            media <= TimeSpan.FromMilliseconds(100) && _janela.Max() <= TimeSpan.FromMilliseconds(130) &&
            _janela.Count(t => t > TimeSpan.FromMilliseconds(120)) == 1;
        // Mantém o teto de consultas e o descanso proporcional mesmo na rede mais rápida.
        bool sustentado = _estaveis >= 12 && _ate100Ms >= 3 && media <= TimeSpan.FromMilliseconds(85);
        var (intervaloMs, descansoMs) = sustentado ? (600, 525) :
            _ate100Ms >= 10 || retomar ? (600, 550) :
            _ate100Ms >= 6 || recuperacaoParcial ? (650, 600) :
            _estaveis >= 3 || intermediario ? (750, 700) : (1000, 850);
        var descanso = TimeSpan.FromMilliseconds(descansoMs);
        if (intervaloMs < 1000 && duracao * 7 > descanso)
            descanso = duracao * 7;

        _pausa = TimeSpan.FromMilliseconds(intervaloMs) - duracao;
        if (_pausa < descanso)
            _pausa = descanso;
    }

    private TimeSpan? AtualizarJanela(TimeSpan duracao)
    {
        if (duracao > TimeSpan.FromMilliseconds(150))
        {
            _janela.Clear();
            return null;
        }

        if (_janela.Count == TamanhoJanela)
            _janela.Dequeue();
        _janela.Enqueue(duracao);
        // Só usa a média após o aquecimento. Picos repetidos impedem a retomada.
        if (_rapidas < 12 || _janela.Count < TamanhoJanela ||
            _janela.Count(t => t > TimeSpan.FromMilliseconds(120)) > 2)
            return null;

        var total = _janela.Sum(t => t.Ticks);
        return TimeSpan.FromTicks((total + TamanhoJanela - 1) / TamanhoJanela);
    }

    public void DesativarAceleracao()
    {
        _incremental = false;
        ConfirmacoesRestantes = 0;
        if (_pausa < _normal)
            _pausa = _normal;
    }

    public void Recuar()
    {
        DesativarAceleracao();
        if (_pausa < TimeSpan.FromSeconds(3))
            _pausa = TimeSpan.FromSeconds(3);
    }

    public TimeSpan EsperaRestante(TimeSpan tempoLocal) =>
        tempoLocal < _pausa ? _pausa - tempoLocal : TimeSpan.Zero;
}
