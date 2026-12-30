using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace PS3Backup;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        bool umaVez = args is ["--uma-vez"] or ["--once"];
        bool organizar = args is ["--organizar-saves" or "--organizar-trofeus"];
        if (args.Length > 0)
            AttachConsole(uint.MaxValue);
        if (args.Length > 0 && !umaVez && !organizar)
        {
            Console.Error.WriteLine("Uso: PS3Backup.exe [--uma-vez | --organizar-saves | --organizar-trofeus]");
            return 2;
        }

        // O mesmo bloqueio cobre o modo de bandeja e as execuções avulsas.
        using var instancia = new Mutex(false, @"Local\PS3Backup", out bool primeira);
        if (!primeira)
        {
            if (umaVez || organizar)
                Console.Error.WriteLine("O PS3Backup já está em execução. Use o ícone na bandeja.");
            return 2;
        }

        if (organizar)
        {
            using var registro = RegistroBackup.TentarAbrir(manterConsole: true);
            bool trofeus = args[0] == "--organizar-trofeus";
            Console.WriteLine($"[Manual] Organizando {(trofeus ? "troféus" : "saves")} no computador.");
            var codigo = OrganizarLocalmente(Configuracao.CaminhoPadrao(), trofeus);
            Console.WriteLine(codigo == 0 ? "[Manual] Organização concluída." : "[Manual] Organização com falhas.");
            return codigo;
        }

        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
        {
            // O cliente aplica o limite por tentativa, inclusive durante a leitura do corpo.
            Timeout = Timeout.InfiniteTimeSpan
        };
        if (umaVez)
            return ExecutarUmaVezAsync(http).GetAwaiter().GetResult();

        ApplicationConfiguration.Initialize();
        using var bandeja = new Bandeja(http);
        Application.Run(bandeja);
        return 0;
    }

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(uint processo);

    // A organização local também pode ser executada com o console desligado.
    internal static int OrganizarLocalmente(string arquivo, bool trofeus)
    {
        try
        {
            var config = Configuracao.Carregar(arquivo);
            var resumo = new ResumoBackup();
            var raiz = Path.Combine(config.PastaRaiz, trofeus ? "Trophy" : "Save");
            if (!Directory.Exists(raiz))
                return 0;
            HistoricoSave.ExigirPastaNormal(raiz);
            if (trofeus)
                OrganizadorTrofeus.ConferirPerfil(raiz, config.Perfis);
            foreach (var perfil in config.Perfis)
            {
                var pasta = config.Perfis.Length > 1 ? Path.Combine(raiz, perfil) : raiz;
                if (trofeus)
                    new OrganizadorTrofeus(pasta, perfil).OrganizarExistentes(resumo, CancellationToken.None);
                else
                    new OrganizadorSaves(pasta, perfil, config.LimiteQuarentena)
                        .OrganizarExistentes(resumo, CancellationToken.None, config.EnderecoPS3);
            }
            if (trofeus)
                GuiasRestauracao.Gravar(raiz, GuiasRestauracao.Trofeus(config.EnderecoPS3, config.Perfis));
            return resumo.Falhas == 0 ? 0 : 1;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException
                                   or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Console.Error.WriteLine($"[ERRO] {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> ExecutarUmaVezAsync(HttpClient http)
    {
        Console.OutputEncoding = Encoding.UTF8;
        using var cancelamento = new CancellationTokenSource();
        void Cancelar(object? remetente, ConsoleCancelEventArgs evento)
        {
            evento.Cancel = true;
            cancelamento.Cancel();
        }

        using var registro = RegistroBackup.TentarAbrir(manterConsole: true);
        Console.CancelKeyPress += Cancelar;
        try
        {
            var resumo = await ExecutarBackupAsync(http, Configuracao.CaminhoPadrao(), cancelamento.Token);
            return resumo.Falhas == 0 && resumo.EmQuarentena == 0 ? 0 : 1;
        }
        catch (OperationCanceledException) when (cancelamento.IsCancellationRequested)
        {
            Console.WriteLine("Backup cancelado.");
            return 130;
        }
        finally
        {
            Console.CancelKeyPress -= Cancelar;
        }
    }

    internal static async Task<ResumoBackup> ExecutarBackupAsync(HttpClient http, string arquivo,
        CancellationToken cancelamento, bool somenteSaves = false)
    {
        var tempo = Stopwatch.StartNew();
        Console.WriteLine(somenteSaves ? "[INÍCIO] Verificando saves" : "[INÍCIO] Verificando todas as categorias");
        var resumo = new ResumoBackup();
        try
        {
            // Recarrega o IP e o índice sem reaproveitar pastas visitadas no ciclo anterior.
            var configuracao = Configuracao.Carregar(arquivo);
            var cliente = new ClienteWebMan(http, TimeSpan.FromSeconds(configuracao.TimeoutSegundos));
            var servico = new ServicoBackup(configuracao, cliente, resumo);
            await servico.ExecutarAsync(cancelamento, somenteSaves);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException
                                   or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            resumo.RegistrarFalha("Inicialização", ex.Message);
        }
        finally
        {
            resumo.ExibirDestaques();
            Console.WriteLine($"Resumo | {resumo.Arquivos} arquivo(s) baixado(s) | " +
                              $"{resumo.Inalterados} inalterado(s) | {resumo.VersoesSalvas} cópia(s) preservada(s) | " +
                              $"{resumo.EmQuarentena} em quarentena | {resumo.Rejeitadas} rejeitada(s) | " +
                              $"{resumo.Falhas - resumo.Rejeitadas} outra(s) falha(s) | " +
                              $"{resumo.Bytes:N0} bytes transferidos | Tempo decorrido: {tempo.Elapsed:hh\\:mm\\:ss\\.fff}");
        }
        return resumo;
    }
}
