namespace PS3Backup;

internal static class AgendadorBackup
{
    private static readonly TimeSpan Intervalo = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan IntervaloCompleto = TimeSpan.FromMinutes(10);

    public static async Task ExecutarAsync(Func<CancellationToken, bool, Task> backup,
        Func<TimeSpan, CancellationToken, Task<bool>> aguardar, CancellationToken cancelamento,
        TimeProvider? relogio = null)
    {
        relogio ??= TimeProvider.System;
        bool somenteSaves = false;
        while (!cancelamento.IsCancellationRequested)
        {
            var inicio = relogio.GetTimestamp();
            await backup(cancelamento, somenteSaves);
            if (cancelamento.IsCancellationRequested)
                break;

            // Conta de início a início. Se um backup demorar mais que um período,
            // pula os horários já vencidos, sem enfileirar novas cópias.
            var duracao = relogio.GetElapsedTime(inicio);
            var espera = Intervalo - TimeSpan.FromTicks(duracao.Ticks % Intervalo.Ticks);
            bool manual = await aguardar(espera, cancelamento);

            // Só a verificação intermediária é parcial. A ação manual ou um
            // atraso que alcance o próximo horário completo reinicia a sequência.
            somenteSaves = !manual && !somenteSaves && duracao < Intervalo
                && relogio.GetElapsedTime(inicio) < IntervaloCompleto;
        }
    }
}
