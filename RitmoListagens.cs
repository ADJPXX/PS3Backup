namespace PS3Backup;

// Somente para listagens sequenciais. O tempo local de parsing e verificação
// de hashes já conta como descanso desde a última resposta do webMAN.
internal sealed class RitmoListagens(int intervaloNormalMs)
{
    private readonly TimeSpan _normal = TimeSpan.FromMilliseconds(intervaloNormalMs);
    private TimeSpan _pausa = TimeSpan.FromMilliseconds(intervaloNormalMs);
    private int _rapidas;
    private int _estaveis;
    private int _ate100Ms;
    private bool _incremental;

    public void IniciarIncremental() => _incremental = true;

    public void RegistrarResposta(TimeSpan duracao)
    {
        if (!_incremental || _normal == TimeSpan.Zero)
            return;

        if (duracao >= TimeSpan.FromMilliseconds(500))
        {
            Recuar();
            return;
        }

        // Mantém o primeiro descanso completo. Para chegar a uma consulta
        // por segundo, exige duas respostas estáveis ou três rápidas.
        _rapidas = duracao <= TimeSpan.FromMilliseconds(180) ? _rapidas + 1 : 0;
        _estaveis = duracao <= TimeSpan.FromMilliseconds(120) ? _estaveis + 1 : 0;
        _ate100Ms = duracao <= TimeSpan.FromMilliseconds(100) ? _ate100Ms + 1 : 0;
        if (_estaveis < 2 && _rapidas < 3)
        {
            _pausa = _normal;
            return;
        }

        // Exige uma sequência maior para reduzir mais 100 ms. Uma única
        // resposta acima do limite já invalida a sequência correspondente.
        var (intervaloMs, descansoMs) = _ate100Ms >= 6 ? (650, 600) :
            _estaveis >= 3 ? (750, 700) : (1000, 850);
        var descanso = TimeSpan.FromMilliseconds(descansoMs);
        if (_estaveis >= 3 && duracao * 7 > descanso)
            descanso = duracao * 7;

        _pausa = TimeSpan.FromMilliseconds(intervaloMs) - duracao;
        if (_pausa < descanso)
            _pausa = descanso;
    }

    public void DesativarAceleracao()
    {
        _incremental = false;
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
