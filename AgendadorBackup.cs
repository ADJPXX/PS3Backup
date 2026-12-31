namespace PS3Backup;

internal enum EstadoMonitoramento { Indisponivel, Lento, Normal }

internal static class AgendadorBackup
{
    // Nova descoberta na rede exige uma pausa maior. A rejeição de um save,
    // por si só, não deve atrasar a próxima leitura.
    public static TimeSpan Pausa(EstadoMonitoramento estado) => estado switch
    {
        EstadoMonitoramento.Normal => TimeSpan.FromSeconds(5),
        EstadoMonitoramento.Lento => TimeSpan.FromSeconds(30),
        _ => TimeSpan.FromMinutes(5)
    };

    public static async Task ExecutarAsync(Func<CancellationToken, Task<EstadoMonitoramento>> backup,
        Func<TimeSpan, CancellationToken, Task> aguardar, CancellationToken cancelamento)
    {
        while (!cancelamento.IsCancellationRequested)
        {
            var estado = await backup(cancelamento);
            if (cancelamento.IsCancellationRequested)
                break;

            // O descanso começa após a conferência. Nunca acumula ciclos, mesmo
            // se o Windows entrar em suspensão ou o usuário antecipar a leitura.
            await aguardar(Pausa(estado), cancelamento);
        }
    }
}
