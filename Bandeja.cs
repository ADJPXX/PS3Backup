using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace PS3Backup;

internal sealed class Bandeja : ApplicationContext
{
    private readonly HttpClient _http;
    private readonly CancellationTokenSource _cancelamento = new();
    private readonly ToolStripMenuItem _estado = new("PS3Backup") { Enabled = false };
    private readonly ToolStripMenuItem _proximo = new() { Enabled = false };
    private readonly ToolStripMenuItem _agora = new("Fazer backup agora") { Enabled = false };
    private readonly ToolStripMenuItem _proteger = new("Proteger save saudável…") { Enabled = false };
    private readonly SemaphoreSlim _operacao = new(1, 1);
    private readonly ContextMenuStrip _menu = new();
    private readonly NotifyIcon _icone;
    private readonly Icon _logo;
    private bool _avisoComRegistro;
    private bool _protecaoSolicitada;

    public Bandeja(HttpClient http)
    {
        _http = http;
        _menu.Items.AddRange([_estado, _proximo, new ToolStripSeparator(), _agora]);
        _proteger.Click += ProtegerAsync;
        _menu.Items.Add(_proteger);
        _menu.Items.Add("Abrir pasta raiz dos backups", null, (_, _) => AbrirPasta());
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

        _icone.BalloonTipClicked += (_, _) =>
        {
            if (_avisoComRegistro)
                Abrir(RegistroBackup.Caminho);
        };

        // Inicia o primeiro ciclo quando a fila de mensagens da bandeja já está ativa.
        Application.Idle += Iniciar;
    }

    private void Sair()
    {
        _agora.Enabled = false;
        _proteger.Enabled = false;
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
            await _operacao.WaitAsync();
            _operacao.Release();
            ExitThread();
        }
    }

    private async Task<EstadoMonitoramento> FazerBackupAsync(CancellationToken cancelamento)
    {
        await _operacao.WaitAsync(cancelamento);
        try
        {
            _agora.Enabled = false;
            _proteger.Text = "Proteger save saudável após a verificação…";
            _proteger.Enabled = true;
            _proximo.Visible = false;
            _estado.Text = "Verificando todas as categorias…";
            _icone.Text = $"PS3Backup | {_estado.Text}";
            var (resumo, comRegistro) = await Task.Run(
                () => ExecutarComRegistroAsync(cancelamento), cancelamento);
            cancelamento.ThrowIfCancellationRequested();
            _estado.Text = $"{DateTime.Now:HH:mm:ss} | {resumo.Arquivos} baixado(s), " +
                           $"{resumo.Inalterados} inalterado(s)";
            if (resumo.VersoesSalvas > 0)
                _estado.Text += resumo.VersoesSalvas == 1
                    ? " | 1 versão preservada"
                    : $" | {resumo.VersoesSalvas} versões preservadas";
            if (resumo.EmQuarentena > 0)
                _estado.Text += $" | {resumo.EmQuarentena} em quarentena";
            if (resumo.CriarAviso(comRegistro) is { } aviso)
            {
                _avisoComRegistro = comRegistro;
                _icone.ShowBalloonTip(10000, aviso.Titulo, aviso.Texto, ToolTipIcon.Warning);
            }
            if (resumo.Rejeitadas > 0)
                _estado.Text += $" | {resumo.Rejeitadas} rejeitada(s)";
            if (resumo.Falhas > resumo.Rejeitadas)
                _estado.Text += $" | {resumo.Falhas - resumo.Rejeitadas} outra(s) falha(s)";
            if (!comRegistro)
                _estado.Text += " | Registro indisponível";
            return resumo.Monitoramento;
        }
        catch (OperationCanceledException) when (cancelamento.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Uma falha neste ciclo não deve encerrar o agendamento.
            _estado.Text = $"Falha às {DateTime.Now:HH:mm:ss} | {ex.Message}";
            return EstadoMonitoramento.Indisponivel;
        }
        finally
        {
            _operacao.Release();
        }
    }

    private async Task<(ResumoBackup Resumo, bool ComRegistro)> ExecutarComRegistroAsync(
        CancellationToken cancelamento)
    {
        var registro = RegistroBackup.TentarAbrir();
        ResumoBackup resumo;
        try
        {
            resumo = await Program.ExecutarBackupAsync(_http, Configuracao.CaminhoPadrao(), cancelamento);
            var pausa = AgendadorBackup.Pausa(resumo.Monitoramento);
            var situacao = resumo.Monitoramento switch
            {
                EstadoMonitoramento.Normal => "Ciclo concluído",
                EstadoMonitoramento.Lento => "Lentidão ou nova tentativa de conexão",
                _ => "Monitoramento temporariamente indisponível"
            };
            Console.WriteLine($"[Monitoramento] {situacao} | Próxima verificação em {pausa.TotalSeconds} s.");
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
        finally
        {
            registro?.Dispose();
        }
        return (resumo, registro?.Disponivel == true);
    }

    private async Task AguardarAsync(TimeSpan espera, CancellationToken cancelamento)
    {
        // Cada espera aceita um único clique, mesmo se ele coincidir com o horário automático.
        using var agora = new SemaphoreSlim(0, 1);
        bool manual = false;
        void Antecipar(object? remetente, EventArgs evento)
        {
            if (manual)
                return;
            manual = true;
            _agora.Enabled = _proteger.Enabled = false;
            agora.Release();
        }

        _proximo.Text = $"Próxima verificação às {DateTime.Now + espera:HH:mm:ss}";
        _proximo.Visible = true;
        _icone.Text = $"PS3Backup | {_proximo.Text}";
        _agora.Click += Antecipar;
        _proteger.Text = "Proteger save saudável…";
        _agora.Enabled = _proteger.Enabled = !_protecaoSolicitada;
        try
        {
            await agora.WaitAsync(espera, cancelamento);
        }
        finally
        {
            _agora.Enabled = false;
            _proteger.Enabled = false;
            _proximo.Visible = false;
            _agora.Click -= Antecipar;
        }
    }

    private async void ProtegerAsync(object? remetente, EventArgs evento)
    {
        if (_cancelamento.IsCancellationRequested || _protecaoSolicitada)
            return;
        _protecaoSolicitada = true;
        bool adquiriu = false;
        _agora.Enabled = false;
        _proteger.Enabled = false;
        string mensagem;
        var icone = MessageBoxIcon.Information;
        string? selecionada = null;
        try
        {
            // Aceita o clique durante uma verificação, mas só abre o seletor
            // quando a publicação e a rotação do histórico tiverem terminado.
            await _operacao.WaitAsync(_cancelamento.Token);
            adquiriu = true;
            _cancelamento.Token.ThrowIfCancellationRequested();
            var config = Configuracao.Carregar(Configuracao.CaminhoPadrao());
            var saves = Path.Combine(config.PastaRaiz, "Save");
            if (!Directory.Exists(saves))
                throw new DirectoryNotFoundException("Aguarde a primeira cópia de um save.");
            using var seletor = new FolderBrowserDialog
            {
                InitialDirectory = saves,
                Description = "Abra o jogo, depois o save e escolha a data de uma versão que você já carregou",
                UseDescriptionForTitle = true,
                ShowNewFolderButton = false
            };
            if (seletor.ShowDialog() != DialogResult.OK || _cancelamento.IsCancellationRequested)
                return;
            selecionada = seletor.SelectedPath;
            var protecao = new ProtecaoSave(config, selecionada);
            var anterior = protecao.Anterior;
            var pergunta = $"Proteger esta versão fora da rotação automática?\n\n{protecao.Versao}";
            if (anterior != null)
                pergunta += $"\n\nA cópia protegida abaixo será substituída após a cópia completa.\n{anterior}";
            if (MessageBox.Show(pergunta, "PS3Backup", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            var token = _cancelamento.Token;
            using var registro = RegistroBackup.TentarAbrir();
            Console.WriteLine($"[Manual] [Save] Protegendo {protecao.Versao}");
            var destino = await Task.Run(() => protecao.Proteger(anterior != null, token), token);
            Console.WriteLine($"[Manual] [Save] [PROTEGIDA] {protecao.Versao} | Destino {destino}");
            mensagem = $"Cópia protegida em\n{destino}";
        }
        catch (OperationCanceledException) when (_cancelamento.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or JsonException
                                   or InvalidDataException or ArgumentException or InvalidOperationException
                                   or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            using var registro = RegistroBackup.TentarAbrir();
            Console.Error.WriteLine($"[Manual] [Save] [FALHA NA PROTEÇÃO] {selecionada} | {ex.Message}");
            mensagem = ex.Message;
            icone = MessageBoxIcon.Warning;
        }
        finally
        {
            _protecaoSolicitada = false;
            if (adquiriu)
                _operacao.Release();
            _agora.Enabled = _proteger.Enabled = !_cancelamento.IsCancellationRequested && _proximo.Available;
        }

        // O backup pode continuar mesmo que o usuário ainda não tenha fechado o aviso.
        if (!_cancelamento.IsCancellationRequested)
            MessageBox.Show(mensagem, "PS3Backup", MessageBoxButtons.OK, icone);
    }

    private static void AbrirPasta(string? categoria = null)
    {
        try
        {
            var config = Configuracao.Carregar(Configuracao.CaminhoPadrao());
            var pasta = categoria == null ? config.PastaRaiz : Path.Combine(config.PastaRaiz, categoria);
            if (categoria == null)
                Directory.CreateDirectory(pasta);
            if (!Directory.Exists(pasta))
                throw new DirectoryNotFoundException($"Pasta indisponível em {pasta}.");
            Process.Start(new ProcessStartInfo(pasta) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is Win32Exception or JsonException or InvalidDataException or ArgumentException
                                   or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            MessageBox.Show(ex.Message, "PS3Backup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
            _operacao.Dispose();
            _cancelamento.Dispose();
        }
        base.Dispose(disposing);
    }
}
