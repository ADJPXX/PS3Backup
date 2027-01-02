using System.Text;
using Xunit;

namespace PS3Backup.Tests;

public sealed class OrganizadorTrofeusTests : IDisposable
{
    private const string Id = "NPWR04712_00";
    private const string Outro = "NPWR00132_00";
    private readonly DirectoryInfo _raiz = Directory.CreateTempSubdirectory("PS3BackupColecoes-");
    private OrganizadorTrofeus Organizador => new(_raiz.FullName, "00000006");

    [Fact]
    public void AgrupaSemMudarDadosNemIncluirGuiasNaPastaDoConsole()
    {
        var dados = CriarColecao(Id, "Gran Turismo®6");
        var pasta = _raiz.CreateSubdirectory("_TROPSYS_");
        File.WriteAllText(Path.Combine(pasta.FullName, "TROPSYS.DAT"), "índice");
        var outra = CriarColecao(Outro, "GTA IV");
        var resumo = new ResumoBackup();
        var organizador = Organizador;
        for (int i = 0; i < 2; i++)
        {
            organizador.OrganizarExistentes(resumo, default);
            Assert.Equal(0, resumo.Falhas);
            var local = Path.Combine(_raiz.FullName, "Gran Turismo 6", Id);
            Assert.Equal(local, organizador.Localizar(Id));
            Assert.False(Directory.Exists(dados));
            Assert.False(Directory.Exists(outra));
            Assert.Equal(Outro, File.ReadAllText(Path.Combine(_raiz.FullName, "GTA IV", Outro, "TROPUSR.DAT")));
            Assert.Equal("índice", File.ReadAllText(Path.Combine(pasta.FullName, "TROPSYS.DAT")));
            Assert.False(File.Exists(Path.Combine(local, GuiasRestauracao.Nome)));
            Assert.Equal(2, Directory.GetFiles(local).Length);
            var guia = File.ReadAllText(Path.Combine(_raiz.FullName, "Gran Turismo 6", GuiasRestauracao.Nome));
            Assert.Contains("/dev_hdd0/home/00000006/trophy/", guia);
        }
    }

    [Fact]
    public void ConflitoNaoMesclaColecoesNemInterrompeOutrosJogos()
    {
        var original = CriarColecao(Id, "Gran Turismo®6");
        var duplicada = _raiz.CreateSubdirectory("Gran Turismo 6/" + Id);
        var anotacao = Path.Combine(duplicada.FullName, "dados");
        File.WriteAllText(anotacao, "manual");
        CriarColecao(Outro, "GTA IV");
        var resumo = new ResumoBackup();
        var organizador = Organizador;
        organizador.OrganizarExistentes(resumo, default);
        Assert.Equal(1, resumo.Falhas);
        Assert.Throws<InvalidDataException>(() => organizador.Localizar(Id));
        Assert.Equal("manual", File.ReadAllText(anotacao));
        Assert.Equal(Id, File.ReadAllText(Path.Combine(original, "TROPUSR.DAT")));
        Assert.Equal(Path.Combine(_raiz.FullName, "GTA IV", Outro), organizador.Localizar(Outro));
    }

    [Theory]
    [InlineData("<trophyconf><title-name>Truncado")]
    [InlineData("<trophyconf><npcommid>NPWR99999_00</npcommid><title-name>Outro</title-name></trophyconf>")]
    [InlineData("<trophyconf><title-name>_TROPSYS_</title-name></trophyconf>")]
    [InlineData("<trophyconf><title-name>../..</title-name></trophyconf>")]
    public void CorrigePastaProvisoriaQuandoChegamOsMetadados(string invalido)
    {
        var pasta = CriarColecao(Id, "Gran Turismo®6");
        var arquivo = Path.Combine(pasta, "TROPCONF.SFM");
        var original = File.ReadAllBytes(arquivo);
        File.WriteAllText(arquivo, invalido);
        var organizador = Organizador;
        var resumo = new ResumoBackup();
        organizador.OrganizarExistentes(resumo, default);
        var provisoria = Path.Combine(_raiz.FullName, $"Sem título ({Id})");
        Assert.Equal(Path.Combine(provisoria, Id), organizador.Localizar(Id));
        Assert.True(File.Exists(Path.Combine(provisoria, GuiasRestauracao.Nome)));
        File.WriteAllBytes(Path.Combine(provisoria, Id, "TROPCONF.SFM"), original);
        organizador.OrganizarExistentes(resumo, default);
        Assert.False(Directory.Exists(provisoria));
        Assert.Equal(Path.Combine(_raiz.FullName, "Gran Turismo 6", Id), organizador.Localizar(Id));
        Assert.Equal(0, resumo.Falhas);
    }

    [Theory]
    [InlineData("{\"Perfil\":\"00000007\"}")]
    [InlineData("{\"Perfil\":\"00000007\",\"Perfil\":\"00000006\"}")]
    public void RecusaTrocaDePerfilEntreAConsultaEACopia(string externo)
    {
        OrganizadorTrofeus.VincularPerfil(_raiz.FullName, "00000006");
        OrganizadorTrofeus.ConferirPerfil(_raiz.FullName, ["00000006"]);
        var controle = Path.Combine(_raiz.FullName, ".perfil.json");
        File.WriteAllText(controle, externo);
        Assert.Throws<InvalidDataException>(() => OrganizadorTrofeus.VincularPerfil(_raiz.FullName, "00000006"));
        Assert.Equal(externo, File.ReadAllText(controle));
    }

    [Fact]
    public void DecodificaEntidadesESeparaDoisIdsDoMesmoJogo()
    {
        CriarColecao(Id, "A &amp; B: Corrida™");
        CriarColecao(Outro, "A &amp; B: Corrida™ Trophies");
        Organizador.OrganizarExistentes(new ResumoBackup(), default);
        var titulo = Assert.Single(_raiz.GetDirectories());
        Assert.Equal("A & B - Corrida", titulo.Name);
        Assert.Equal(2, titulo.GetDirectories().Length);
    }

    [Fact]
    public void UsaSfoSeDisponivelSemSfm()
    {
        var pasta = _raiz.CreateSubdirectory(Id);
        File.WriteAllBytes(Path.Combine(pasta.FullName, "PARAM.SFO"), SaveSimulado.Sfo());
        Organizador.OrganizarExistentes(new ResumoBackup(), default);
        Assert.True(File.Exists(Path.Combine(_raiz.FullName, "ABC", Id, "PARAM.SFO")));
    }

    private string CriarColecao(string id, string titulo)
    {
        var pasta = _raiz.CreateSubdirectory(id).FullName;
        var xml = $"<trophyconf version=\"1.1\"><npcommid>{id}</npcommid><title-name>{titulo}</title-name></trophyconf>";
        File.WriteAllBytes(Path.Combine(pasta, "TROPCONF.SFM"), [0xff, 0, .. Encoding.UTF8.GetBytes(xml), 0, 0]);
        File.WriteAllText(Path.Combine(pasta, "TROPUSR.DAT"), id);
        return pasta;
    }

    public void Dispose() => _raiz.Delete(recursive: true);
}
