namespace PS3Backup;

internal static class AgendadorBackup
{
    private static readonly TimeSpan Intervalo = TimeSpan.FromMinutes(10);

    public static async Task ExecutarAsync(Func<CancellationToken, Task> backup,
        Func<TimeSpan, CancellationToken, Task> aguardar, CancellationToken cancelamento,
        TimeProvider? relogio = null)
    {
        relogio ??= TimeProvider.System;
        while (!cancelamento.IsCancellationRequested)
        {
            var inicio = relogio.GetTimestamp();
            await backup(cancelamento);
            if (cancelamento.IsCancellationRequested)
                break;

            // Conta de início a início. Se um backup demorar mais que um período,
            // pula os horários já vencidos, sem enfileirar novas cópias.
            var duracao = relogio.GetElapsedTime(inicio);
            var espera = Intervalo - TimeSpan.FromTicks(duracao.Ticks % Intervalo.Ticks);
            await aguardar(espera, cancelamento);
        }
    }
}
