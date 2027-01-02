using System.Text;
using System.Text.Json;
using Xunit;

namespace PS3Backup.Tests;

public sealed class OrganizadorSavesTests : IDisposable
{
    private const string Perfil = "00000006";
    private const string Antiga = "2026-12-29_15-11-50-301";
    private const string Data = "29_12_2026 - 15_11_50";
    private readonly DirectoryInfo _raiz = Directory.CreateTempSubdirectory("PS3BackupJogos-");
    private string Save => Path.Combine(_raiz.FullName, "Save");

    [Theory]
    [InlineData(null)]
    [InlineData(HistoricoSave.Quarentena)]
    public void InterrupcaoAntesDaPrimeiraVersaoNaoCriaGuiaNaRaiz(string? grupo)
    {
        const string id = "BCJS37016-GAME6";
        var pasta = Path.Combine(Save, id);
        var controle = Path.Combine(pasta, grupo ?? "", ".versoes.json");
        Directory.CreateDirectory(Path.GetDirectoryName(controle)!);
        File.WriteAllText(controle, JsonSerializer.Serialize(new
        {
            Perfil, Jogo = id, Grupo = grupo, Pastas = new[] { Data }, Publicando = true
        }));
        var resumo = new ResumoBackup();
        var organizador = new OrganizadorSaves(Save, Perfil, 3);
        organizador.OrganizarExistentes(resumo, default, new Uri("http://ps3"));

        Assert.Equal(0, resumo.Falhas);
        Assert.Equal(pasta, organizador.Localizar(id));
        Assert.False(File.Exists(controle));
        Assert.Empty(Directory.GetFiles(Save, GuiasRestauracao.Nome, SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("Gran Turismo®6 (Backup)", "Gran Turismo 6")]
    [InlineData("Gran Turismo®6", "Gran Turismo 6")]
    [InlineData("Grand Theft Auto IV", "GTA IV")]
    [InlineData("F1\u00a02012™", "F1 2012")]
    [InlineData("God of War: Ascension™", "God of War - Ascension")]
    [InlineData("  Brütal Legend... ", "Brütal Legend")]
    [InlineData("CON", "_CON")]
    [InlineData(" /AUX", "_AUX")]
    [InlineData("../..", null)]
    [InlineData(" ", null)]
    public void UsaTitulosLegiveisSemCriarCaminhos(string titulo, string? esperado) =>
        Assert.Equal(esperado, NomeJogo.Normalizar(titulo));

    [Fact]
    public void OrganizaVariosJogosPreservaTodosOsIdentificadoresERepeteSemMudancas()
    {
        var saves = new[]
        {
            ("BCJS37016-GAME6", "Gran Turismo®6", "Gran Turismo 6"),
            ("BCJS37016-BKUP6", "Gran Turismo®6 (Backup)", "Gran Turismo 6"),
            ("BLUS30127PROFILE", "Grand Theft Auto IV", "GTA IV"),
            ("BLUS30127SGTA412", "Grand Theft Auto IV", "GTA IV"),
            ("BLES01311AUTOSAVE", "F1 2011™", "F1 2011")
        };
        foreach (var (id, titulo, _) in saves)
            CriarHistorico(Save, id, titulo);
        var resumo = new ResumoBackup();
        var organizador = new OrganizadorSaves(Save, Perfil, 3);
        for (int i = 0; i < 2; i++)
        {
            organizador.OrganizarExistentes(resumo, default, new Uri("http://ps3"));
            Assert.Equal(0, resumo.Falhas);
            Assert.Equal(3, Directory.GetDirectories(Save).Length);
            foreach (var (id, _, jogo) in saves)
            {
                var esperado = Path.Combine(Save, jogo, id);
                Assert.Equal(esperado, organizador.Localizar(id));
                Assert.False(Directory.Exists(Path.Combine(Save, id)));
                var historico = new HistoricoSave(esperado, Perfil);
                Assert.Equal(Path.Combine(esperado, Data), Assert.Single(historico.Versoes));
                Assert.Equal(id, File.ReadAllText(Path.Combine(historico.Atual, "dados")));
                Assert.Contains($"/savedata/{id}/", File.ReadAllText(Path.Combine(esperado, GuiasRestauracao.Nome)));
                Assert.True(File.Exists(Path.Combine(Save, jogo, GuiasRestauracao.Nome)));
            }
        }
    }

    [Fact]
    public void NovoSaveDoMesmoDiscoReutilizaPastaSemMoverAsVersoesExistentes()
    {
        var jogo = Path.Combine(Save, "Gran Turismo 6");
        CriarHistorico(jogo, "BCJS37016-GAME6", "Gran Turismo®6");
        var organizador = new OrganizadorSaves(Save, Perfil, 3);
        organizador.OrganizarExistentes(new ResumoBackup(), default);
        var nova = CriarHistorico(Save, "BCJS37016-BKUP6", "Dados de backup");
        Assert.Equal(Path.Combine(jogo, "BCJS37016-BKUP6"), organizador.Agrupar(nova));
        Assert.Equal(2, Directory.GetDirectories(jogo).Length);
        Assert.Single(Directory.GetDirectories(Save));
    }

    [Fact]
    public void HistoricosDuplicadosSaoPreservadosSemImpedirOutrosJogos()
    {
        var a = CriarHistorico(Save, "BLUS30127PROFILE", "Grand Theft Auto IV");
        var b = CriarHistorico(Path.Combine(Save, "GTA IV"), "BLUS30127PROFILE", "Grand Theft Auto IV");
        CriarHistorico(Save, "BCJS37016-GAME6", "Gran Turismo®6");
        var resumo = new ResumoBackup();
        var organizador = new OrganizadorSaves(Save, Perfil, 3);
        organizador.OrganizarExistentes(resumo, default);
        Assert.Equal(1, resumo.Falhas);
        Assert.Throws<InvalidDataException>(() => organizador.Localizar("BLUS30127PROFILE"));
        Assert.True(File.Exists(Path.Combine(a, Antiga, "dados")));
        Assert.True(File.Exists(Path.Combine(b, Antiga, "dados")));
        Assert.Equal(Path.Combine(Save, "Gran Turismo 6", "BCJS37016-GAME6"),
            organizador.Localizar("BCJS37016-GAME6"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DescobreTituloSemLevarNotasParticularesDaPastaProvisoria(bool comNotas)
    {
        const string id = "BCJS37016-GAME6";
        var provisoria = Path.Combine(Save, "BCJS37016");
        CriarHistorico(provisoria, id, "Gran Turismo®6");
        GuiasRestauracao.Gravar(provisoria, GuiasRestauracao.Jogo());
        if (comNotas)
            File.WriteAllText(Path.Combine(provisoria, "notas.txt"), "manter");
        var organizador = new OrganizadorSaves(Save, Perfil, 3);
        var resumo = new ResumoBackup();
        organizador.OrganizarExistentes(resumo, default, new Uri("http://ps3"));
        Assert.Equal(0, resumo.Falhas);
        var titulo = Path.Combine(Save, "Gran Turismo 6");
        Assert.Equal(Path.Combine(titulo, id), organizador.Localizar(id));
        Assert.True(File.Exists(Path.Combine(titulo, GuiasRestauracao.Nome)));
        Assert.False(File.Exists(Path.Combine(titulo, "notas.txt")));
        Assert.Equal(comNotas, Directory.Exists(provisoria));
        if (comNotas)
            Assert.Equal("manter", File.ReadAllText(Path.Combine(provisoria, "notas.txt")));
    }

    [Fact]
    public void SemTituloUsaCodigoEConservaPastasParticulares()
    {
        CriarHistorico(Save, "BLUS30127PROFILE", "");
        var avulsa = Directory.CreateDirectory(Path.Combine(Save, "Anotações"));
        File.WriteAllText(Path.Combine(avulsa.FullName, "pessoal.txt"), "manter");
        var organizador = new OrganizadorSaves(Save, Perfil, 3);
        organizador.OrganizarExistentes(new ResumoBackup(), default);
        Assert.Equal(Path.Combine(Save, "BLUS30127", "BLUS30127PROFILE"), organizador.Localizar("BLUS30127PROFILE"));
        Assert.Equal("manter", File.ReadAllText(Path.Combine(avulsa.FullName, "pessoal.txt")));
    }

    private static string CriarHistorico(string raiz, string id, string titulo)
    {
        var pasta = Path.Combine(raiz, id);
        var dados = Directory.CreateDirectory(Path.Combine(pasta, Antiga)).FullName;
        var texto = Encoding.UTF8.GetBytes(titulo + "\0");
        var sfo = SaveSimulado.Sfo()[..44].Concat(texto).ToArray();
        BitConverter.GetBytes(texto.Length).CopyTo(sfo, 24);
        BitConverter.GetBytes(texto.Length).CopyTo(sfo, 28);
        File.WriteAllBytes(Path.Combine(dados, "PARAM.SFO"), sfo);
        File.WriteAllText(Path.Combine(dados, "dados"), id);
        File.WriteAllText(Path.Combine(pasta, ".versoes.json"),
            JsonSerializer.Serialize(new { Perfil, Jogo = id, Pastas = new[] { Antiga } }));
        return pasta;
    }

    public void Dispose() => _raiz.Delete(recursive: true);
}
