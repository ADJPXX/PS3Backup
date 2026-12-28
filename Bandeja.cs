using System.ComponentModel;
using System.Diagnostics;

namespace PS3Backup;

internal sealed class Bandeja : ApplicationContext
{
    private readonly HttpClient _http;
    private readonly CancellationTokenSource _cancelamento = new();
    private readonly ToolStripMenuItem _estado = new("PS3Backup") { Enabled = false };
    private readonly ToolStripMenuItem _proximo = new() { Enabled = false };
    private readonly ToolStripMenuItem _agora = new("Fazer backup agora") { Enabled = false };
    private readonly ContextMenuStrip _menu = new();
    private readonly NotifyIcon _icone;
    private readonly Icon _logo;

    public Bandeja(HttpClient http)
    {
        _http = http;
        _menu.Items.AddRange([_estado, _proximo, new ToolStripSeparator(), _agora]);
        _menu.Items.Add("Abrir configuração", null, (_, _) => Abrir(Configuracao.CaminhoPadrao()));
        _menu.Items.Add("Abrir registro", null, (_, _) => Abrir(RegistroBackup.Caminho));
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("Sair", null, (_, _) => Sair());

        _logo = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? new Icon(SystemIcons.Application, 16, 16);
        _icone = new NotifyIcon
        {
            Icon = _logo,
            Text = "PS3Backup",
            ContextMenuStrip = _menu,
            Visible = true
        };

        // Inicia o primeiro ciclo quando a fila de mensagens da bandeja já está ativa.
        Application.Idle += Iniciar;
    }

    private void Sair()
    {
        _agora.Enabled = false;
        _icone.Text = "PS3Backup | Encerrando…";
        _cancelamento.Cancel();
    }

    private async void Iniciar(object? remetente, EventArgs evento)
    {
        Application.Idle -= Iniciar;
        try
        {
            await AgendadorBackup.ExecutarAsync(FazerBackupAsync, AguardarAsync, _cancelamento.Token);
        }
        catch (OperationCanceledException) when (_cancelamento.IsCancellationRequested)
        {
            // Sair cancela tanto a espera quanto uma transferência em andamento.
        }
        finally
        {
            ExitThread();
        }
    }

    private async Task FazerBackupAsync(CancellationToken cancelamento)
    {
        _agora.Enabled = false;
        _proximo.Visible = false;
        _estado.Text = "Backup em andamento…";
        _icone.Text = "PS3Backup | Backup em andamento";
        try
        {
            var (resumo, comRegistro) = await Task.Run(() => ExecutarComRegistroAsync(cancelamento), cancelamento);
            _estado.Text = resumo.Falhas == 0
                ? $"{DateTime.Now:HH:mm} | {resumo.Arquivos} baixados, {resumo.Inalterados} inalterados"
                : $"{DateTime.Now:HH:mm} | {resumo.Falhas} falha(s)";
            if (!comRegistro)
                _estado.Text += " | Registro indisponível";
        }
        catch (OperationCanceledException) when (cancelamento.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Uma falha neste ciclo não deve encerrar o agendamento.
            _estado.Text = $"Falha às {DateTime.Now:HH:mm} | {ex.Message}";
        }
    }

    private async Task<(ResumoBackup Resumo, bool ComRegistro)> ExecutarComRegistroAsync(CancellationToken cancelamento)
    {
        using var registro = RegistroBackup.TentarAbrir();
        Console.WriteLine($"\n[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] Iniciando backup");
        try
        {
            var resumo = await Program.ExecutarBackupAsync(_http, Configuracao.CaminhoPadrao(), cancelamento);
            return (resumo, registro != null);
        }
        catch (OperationCanceledException) when (cancelamento.IsCancellationRequested)
        {
            Console.WriteLine("Backup cancelado.");
            throw;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ERRO] {ex.Message}");
            throw;
        }
    }

    private async Task AguardarAsync(TimeSpan espera, CancellationToken cancelamento)
    {
        // Cada espera aceita um único clique, mesmo se ele coincidir com o horário automático.
        using var agora = new SemaphoreSlim(0, 1);
        void Antecipar(object? remetente, EventArgs evento)
        {
            _agora.Enabled = false;
            agora.Release();
        }

        _proximo.Text = $"Próximo backup às {DateTime.Now + espera:HH:mm:ss}";
        _proximo.Visible = true;
        _icone.Text = $"PS3Backup | {_proximo.Text}";
        _agora.Click += Antecipar;
        _agora.Enabled = true;
        try
        {
            await agora.WaitAsync(espera, cancelamento);
        }
        finally
        {
            _agora.Enabled = false;
            _agora.Click -= Antecipar;
        }
    }

    private static void Abrir(string caminho)
    {
        try
        {
            if (!File.Exists(caminho))
                throw new FileNotFoundException($"Arquivo indisponível em {caminho}. Verifique a permissão de gravação.");
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe"))
            {
                ArgumentList = { caminho }
            })?.Dispose();
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(ex.Message, "PS3Backup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Application.Idle -= Iniciar;
            _icone.Dispose();
            _menu.Dispose();
            _logo.Dispose();
            _cancelamento.Dispose();
        }
        base.Dispose(disposing);
    }
}
