using System.Text.Json;
using Xunit;

namespace PS3Backup.Tests;

public sealed class HistoricoSaveTests : IDisposable
{
    private const string Perfil = "00000006";
    private const string Primeira = "2026-12-29_15-00-00-000";
    private const string PrimeiraNova = "29_12_2026 - 15_00_00";
    private const string Segunda = "2026-12-29_15-00-00-200";
    private const string SegundaNova = "29_12_2026 - 15_00_01";
    private readonly DirectoryInfo _raiz = Directory.CreateTempSubdirectory("PS3BackupVersoes-");
    private string Jogo => Path.Combine(_raiz.FullName, "Jogo");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecuperaMigracaoInterrompidaAntesOuDepoisDeMoverOOriginal(bool movido)
    {
        var destino = Jogo + HistoricoSave.SufixoMigracao;
        Directory.CreateDirectory(destino);
        GravarControle(destino, [Primeira]);
        var origem = movido ? Path.Combine(destino, Primeira) : Jogo;
        Directory.CreateDirectory(origem);
        File.WriteAllText(Path.Combine(origem, "PARAM.SFO"), "anterior");

        var historico = new HistoricoSave(Jogo, Perfil);
        historico.MigrarSeNecessario();

        Assert.False(Directory.Exists(destino));
        Assert.Equal(Path.Combine(Jogo, Primeira), historico.Atual);
        Assert.Equal("anterior", File.ReadAllText(Path.Combine(historico.Atual, "PARAM.SFO")));
        historico.AtualizarDatas(3);
        Assert.Equal(Path.Combine(Jogo, PrimeiraNova), historico.Atual);
        Assert.Equal("anterior", File.ReadAllText(Path.Combine(historico.Atual, "PARAM.SFO")));
    }

    [Fact]
    public void ConcluiRotacaoInterrompidaSemApagarOutraVersao()
    {
        string[] nomes = [Primeira, "2026-12-29_15-05-00-000", "2026-12-29_15-10-00-000", "2026-12-29_15-15-00-000"];
        foreach (var nome in nomes.Skip(1))
            Directory.CreateDirectory(Path.Combine(Jogo, nome));
        GravarControle(Jogo, nomes);
        var historico = new HistoricoSave(Jogo, Perfil);
        historico.AplicarLimite();
        Assert.Equal(3, Directory.GetDirectories(Jogo).Length);
        Assert.Equal(Path.Combine(Jogo, nomes[^1]), historico.Atual);
        Assert.DoesNotContain(Primeira, File.ReadAllText(Path.Combine(Jogo, ".versoes.json")));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void RecuperaPublicacaoAntesOuDepoisDaRenomeacao(bool haviaAnterior, bool movida)
    {
        Directory.CreateDirectory(Jogo);
        var pastas = new List<string>();
        if (haviaAnterior)
        {
            CriarVersao(Jogo, PrimeiraNova, "original");
            pastas.Add(PrimeiraNova);
        }
        if (movida)
            CriarVersao(Jogo, SegundaNova, "nova");
        pastas.Add(SegundaNova);
        var controle = Path.Combine(Jogo, ".versoes.json");
        File.WriteAllText(controle, JsonSerializer.Serialize(
            new { Perfil, Jogo = "Jogo", Pastas = pastas, Publicando = true }));

        var recuperado = new HistoricoSave(Jogo, Perfil);
        if (!movida)
            pastas.Remove(SegundaNova);
        Assert.Equal(pastas, recuperado.Versoes.Select(p => Path.GetFileName(p)));
        Assert.Equal(pastas.Count > 0, File.Exists(controle));
        if (haviaAnterior)
            Assert.Equal("original", Ler(recuperado.Versoes.First()));
        if (movida)
            Assert.Equal("nova", Ler(recuperado.Atual));

        var reaberto = new HistoricoSave(Jogo, Perfil);
        reaberto.Publicar(CriarVersao(_raiz.FullName, "nova", "seguinte"), SegundaNova);
        Assert.Equal("seguinte", Ler(new HistoricoSave(Jogo, Perfil).Atual));
        Assert.Equal(pastas.Count + 1, reaberto.Versoes.Count());
    }

    [Fact]
    public void RotacaoRecusaAlteracaoExternaAoControleSemMoverPastas()
    {
        string[] nomes = [PrimeiraNova, SegundaNova, "29_12_2026 - 15_00_02", "29_12_2026 - 15_00_03"];
        foreach (var nome in nomes)
            CriarVersao(Jogo, nome, nome);
        GravarControle(Jogo, nomes);
        var historico = new HistoricoSave(Jogo, Perfil);
        GravarControle(Jogo, nomes.Reverse().ToArray());

        Assert.Throws<InvalidDataException>(historico.AplicarLimite);
        Assert.All(nomes, nome => Assert.Equal(nome, Ler(Path.Combine(Jogo, nome))));
        Assert.Equal(PrimeiraNova, Path.GetFileName(new HistoricoSave(Jogo, Perfil).Atual));
    }

    [Fact]
    public void PublicacaoRecusaControleCriadoPorOutraInstancia()
    {
        var atrasado = new HistoricoSave(Jogo, Perfil);
        var atualizado = new HistoricoSave(Jogo, Perfil);
        atualizado.Publicar(CriarVersao(_raiz.FullName, "anterior", "original"), PrimeiraNova);
        var temporaria = CriarVersao(_raiz.FullName, "temporaria", "outra versão");
        Assert.Throws<InvalidDataException>(() => atrasado.Publicar(temporaria, SegundaNova));
        Assert.Equal("outra versão", Ler(temporaria));
        Assert.Equal("original", Ler(Assert.Single(new HistoricoSave(Jogo, Perfil).Versoes)));
    }

    [Fact]
    public void FalhaDeRenomeacaoNaoDeixaRegistroDaNovaVersao()
    {
        var historico = new HistoricoSave(Jogo, Perfil);
        historico.Publicar(CriarVersao(_raiz.FullName, "original", "primeira"), PrimeiraNova);
        // O sistema de arquivos não permite renomear um ancestral para dentro de si próprio.
        var erro = Record.Exception(() => historico.Publicar(Jogo, SegundaNova));
        Assert.True(erro is IOException or UnauthorizedAccessException);
        var reaberto = new HistoricoSave(Jogo, Perfil);
        Assert.Equal("primeira", Ler(Assert.Single(reaberto.Versoes)));
        Assert.False(Directory.Exists(Path.Combine(Jogo, SegundaNova)));
    }

    [Fact]
    public void NovaVersaoNaoReutilizaNomeQuePermaneceuSomenteNaProtegida()
    {
        var protegido = Path.Combine(Jogo, HistoricoSave.Protegido);
        CriarVersao(protegido, PrimeiraNova, "protegida");
        GravarControle(protegido, [PrimeiraNova], HistoricoSave.Protegido);
        var historico = new HistoricoSave(Jogo, Perfil);
        historico.Publicar(CriarVersao(_raiz.FullName, "nova", "nova"), PrimeiraNova);

        Assert.Equal(SegundaNova, Path.GetFileName(historico.Atual));
        Assert.Equal("protegida", Ler(historico.AbrirProtegido().Atual));
    }

    [Theory]
    [InlineData("controle")]
    [InlineData("alterado")]
    [InlineData("apagado")]
    [InlineData("novo")]
    [InlineData("mesmaDataETamanho")]
    public void ProtecaoRecusaMudancaAposSelecao(string tipo)
    {
        var perfil = new Configuracao
        {
            EnderecoPS3 = new Uri("http://ps3"), Perfis = [Perfil], PastaRaiz = _raiz.FullName,
            ArquivosWebMan = ["/dev_hdd0/tmp/wm_config.bin"], TimeoutSegundos = 30
        };
        var jogo = Path.Combine(_raiz.FullName, "Save", "ABC", "Jogo");
        foreach (var nome in new[] { PrimeiraNova, SegundaNova })
        {
            var versao = CriarVersao(jogo, nome, nome);
            File.WriteAllBytes(Path.Combine(versao, "PARAM.SFO"), SaveSimulado.Sfo());
        }
        GravarControle(jogo, [PrimeiraNova, SegundaNova]);
        var anterior = new ProtecaoSave(perfil, Path.Combine(jogo, PrimeiraNova)).Proteger(false, default);
        var selecao = Path.Combine(jogo, SegundaNova);
        var escolha = new ProtecaoSave(perfil, selecao);
        var dados = Path.Combine(selecao, "dados");
        switch (tipo)
        {
            case "controle": GravarControle(jogo, [PrimeiraNova]); break;
            case "alterado": File.AppendAllText(dados, "mais"); break;
            case "apagado": File.Delete(dados); break;
            case "novo": File.WriteAllText(dados + ".novo", "novo"); break;
            case "mesmaDataETamanho":
                var data = File.GetLastWriteTimeUtc(dados);
                File.WriteAllText(dados, PrimeiraNova);
                File.SetLastWriteTimeUtc(dados, data);
                break;
        }

        Assert.Throws<InvalidDataException>(() => escolha.Proteger(true, default));
        Assert.Equal(PrimeiraNova, Ler(anterior));
        Assert.Empty(_raiz.GetDirectories("*.tmp", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("../outra")]
    [InlineData("pasta-manual")]
    [InlineData("2026-12-29_15-00-00-000")]
    public void RecusaRotacaoComCaminhosInvalidosOuRepetidos(string nome)
    {
        Directory.CreateDirectory(Path.Combine(Jogo, Primeira));
        GravarControle(Jogo, [nome, Primeira]);
        Assert.Throws<InvalidDataException>(() => new HistoricoSave(Jogo, Perfil));
        Assert.True(Directory.Exists(Path.Combine(Jogo, Primeira)));
    }

    [Fact]
    public void IgnoraTemporarioDoControleAposInterrupcaoSemRemoverArquivos()
    {
        Directory.CreateDirectory(Jogo);
        var temporario = Path.Combine(Jogo, $".versoes.json.{Guid.NewGuid():N}.tmp");
        File.WriteAllText(temporario, "parcial");
        var historico = new HistoricoSave(Jogo, Perfil);
        Assert.False(historico.TemCopia);
        historico.Publicar(CriarVersao(_raiz.FullName, "nova", "novo"), PrimeiraNova);
        Assert.Equal("novo", Ler(Assert.Single(new HistoricoSave(Jogo, Perfil).Versoes)));
        Assert.Equal("parcial", File.ReadAllText(temporario));
    }

    [Fact]
    public void RecusaChavesDuplicadasNoHistoricoSemAlterarVersoes()
    {
        var original = CriarVersao(Jogo, PrimeiraNova, "original");
        GravarControle(Jogo, [PrimeiraNova]);
        var arquivo = Path.Combine(Jogo, ".versoes.json");
        File.WriteAllText(arquivo, "{\"Perfil\":\"00000007\"," + File.ReadAllText(arquivo)[1..]);
        Assert.Throws<InvalidDataException>(() => new HistoricoSave(Jogo, Perfil));
        Assert.Equal("original", Ler(original));
    }

    [Fact]
    public void RetomaOPlanoOriginalMesmoSeOSegundoAnteriorFicouLivre()
    {
        CriarVersao(Jogo, Primeira, "original");
        GravarControle(Jogo, [Primeira], plano: new() { [Primeira] = SegundaNova });
        var historico = new HistoricoSave(Jogo, Perfil);
        historico.AtualizarDatas(3);
        Assert.Equal(SegundaNova, Path.GetFileName(historico.Atual));
        Assert.Equal("original", Ler(historico.Atual));
    }

    [Fact]
    public void PerfisDiferentesNaoCompartilhamRotacao()
    {
        Directory.CreateDirectory(Path.Combine(Jogo, Primeira));
        GravarControle(Jogo, [Primeira]);
        Assert.Throws<InvalidDataException>(() => new HistoricoSave(Jogo, "00000007"));
        Assert.True(Directory.Exists(Path.Combine(Jogo, Primeira)));
    }

    [Fact]
    public void ConverteGruposPreservandoSegundosDistintosEReferenciaDaProtegida()
    {
        CriarVersao(Jogo, Primeira, "mais antiga");
        CriarVersao(Jogo, Segunda, "mais recente");
        GravarControle(Jogo, [Primeira, Segunda]);
        var protegido = Path.Combine(Jogo, HistoricoSave.Protegido);
        CriarVersao(protegido, Segunda, "protegida");
        GravarControle(protegido, [Segunda], HistoricoSave.Protegido);
        var quarentena = Path.Combine(Jogo, HistoricoSave.Quarentena);
        CriarVersao(quarentena, Primeira, "isolada");
        GravarControle(quarentena, [Primeira], HistoricoSave.Quarentena);

        var historico = new HistoricoSave(Jogo, Perfil);
        Assert.Equal(Segunda, Path.GetFileName(historico.Atual));
        historico.AtualizarDatas(3);
        var reaberto = new HistoricoSave(Jogo, Perfil);
        reaberto.AtualizarDatas(3);
        Assert.Equal([PrimeiraNova, SegundaNova], reaberto.Versoes.Select(p => Path.GetFileName(p)));
        Assert.Equal("mais antiga", Ler(reaberto.Versoes.First()));
        Assert.Equal("mais recente", Ler(reaberto.Atual));
        Assert.Equal(SegundaNova, Path.GetFileName(reaberto.AbrirProtegido().Atual));
        Assert.Equal("protegida", Ler(reaberto.AbrirProtegido().Atual));
        Assert.Equal(PrimeiraNova, Path.GetFileName(reaberto.AbrirQuarentena(3).Atual));
        Assert.Equal("isolada", Ler(reaberto.AbrirQuarentena(3).Atual));
    }

    [Fact]
    public void ReservaSegundoSeguinteSemSobrescreverArquivoOuPastaAvulsa()
    {
        CriarVersao(Jogo, Primeira, "anterior");
        GravarControle(Jogo, [Primeira]);
        CriarVersao(Jogo, PrimeiraNova, "manual");
        File.WriteAllText(Path.Combine(Jogo, SegundaNova), "avulso");
        var historico = new HistoricoSave(Jogo, Perfil);
        historico.AtualizarDatas(3);
        Assert.Equal("29_12_2026 - 15_00_02", Path.GetFileName(historico.Atual));
        var temporaria = CriarVersao(_raiz.FullName, "nova", "nova");
        historico.Publicar(temporaria, PrimeiraNova);

        Assert.Equal("29_12_2026 - 15_00_03", Path.GetFileName(historico.Atual));
        Assert.Equal("manual", Ler(Path.Combine(Jogo, PrimeiraNova)));
        Assert.Equal("avulso", File.ReadAllText(Path.Combine(Jogo, SegundaNova)));
        Assert.Equal("anterior", Ler(historico.Versoes.First()));
        Assert.Equal("nova", Ler(historico.Atual));
    }

    [Fact]
    public void RotacaoUsaOrdemDoRegistroMesmoAoMudarMesEAno()
    {
        var historico = new HistoricoSave(Jogo, Perfil);
        foreach (var data in new[] { "2026-12-31_23-59-59-010", "2026-12-31_23-59-59-020",
                     "01_01_2027 - 00_00_01", "01_02_2027 - 00_00_00" })
            historico.Publicar(CriarVersao(_raiz.FullName, "nova", data), data);
        historico.AplicarLimite();

        Assert.Equal(["01_01_2027 - 00_00_00", "01_01_2027 - 00_00_01", "01_02_2027 - 00_00_00"],
            new HistoricoSave(Jogo, Perfil).Versoes.Select(p => Path.GetFileName(p)));
        Assert.False(Directory.Exists(Path.Combine(Jogo, "31_12_2026 - 23_59_59")));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void RetomaRenomeacaoEmQualquerEtapaSemGravarAoConsultar(int movidas)
    {
        CriarVersao(Jogo, movidas > 0 ? PrimeiraNova : Primeira, "um");
        CriarVersao(Jogo, movidas > 1 ? SegundaNova : Segunda, "dois");
        GravarControle(Jogo, [Primeira, Segunda], plano: new() { [Primeira] = PrimeiraNova, [Segunda] = SegundaNova });
        var arquivo = Path.Combine(Jogo, ".versoes.json");
        var antes = File.ReadAllText(arquivo);
        var historico = new HistoricoSave(Jogo, Perfil);
        Assert.Equal(antes, File.ReadAllText(arquivo));
        Assert.Equal("dois", Ler(historico.Atual));

        historico.AtualizarDatas(3);
        Assert.DoesNotContain(Primeira, File.ReadAllText(arquivo));
        var reaberto = new HistoricoSave(Jogo, Perfil);
        Assert.Equal([PrimeiraNova, SegundaNova], reaberto.Versoes.Select(p => Path.GetFileName(p)));
        Assert.Equal(["um", "dois"], reaberto.Versoes.Select(Ler));
    }

    [Theory]
    [InlineData("../avulsa")]
    [InlineData("pasta-manual")]
    [InlineData(PrimeiraNova)]
    public void RecusaPlanoInvalidoOuComDestinoAmbiguo(string destino)
    {
        CriarVersao(Jogo, Primeira, "original");
        CriarVersao(Jogo, PrimeiraNova, "outra");
        GravarControle(Jogo, [Primeira], plano: new() { [Primeira] = destino });
        Assert.Throws<InvalidDataException>(() => new HistoricoSave(Jogo, Perfil));
        Assert.Equal("original", Ler(Path.Combine(Jogo, Primeira)));
        Assert.Equal("outra", Ler(Path.Combine(Jogo, PrimeiraNova)));
    }

    private static string CriarVersao(string pasta, string versao, string conteudo)
    {
        var criada = Directory.CreateDirectory(Path.Combine(pasta, versao));
        File.WriteAllText(Path.Combine(criada.FullName, "dados"), conteudo);
        return criada.FullName;
    }

    private static string Ler(string pasta) => File.ReadAllText(Path.Combine(pasta, "dados"));

    private static void GravarControle(string pasta, string[] nomes, string? grupo = null,
        Dictionary<string, string>? plano = null) =>
        File.WriteAllText(Path.Combine(pasta, ".versoes.json"),
            JsonSerializer.Serialize(new { Perfil, Jogo = "Jogo", Pastas = nomes, Grupo = grupo, NovasDatas = plano }));

    public void Dispose() => _raiz.Delete(recursive: true);
}
