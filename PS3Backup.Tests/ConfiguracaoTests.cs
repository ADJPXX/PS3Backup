using System.Text.Json;
using Xunit;

namespace PS3Backup.Tests;

public sealed class ConfiguracaoTests : IDisposable
{
    private readonly DirectoryInfo _pasta = Directory.CreateTempSubdirectory("PS3BackupConfig-");
    private string Arquivo => Path.Combine(_pasta.FullName, "appsettings.json");

    [Fact]
    public void CaminhoPadraoFicaAoLadoDoExecutavel()
    {
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), Configuracao.CaminhoPadrao());
    }

    [Fact]
    public void CriaConfiguracaoComOsPadroesQuandoOArquivoNaoExiste()
    {
        var config = Configuracao.Carregar(Arquivo);

        Assert.Equal(Arquivo, config.Arquivo);
        Assert.Equal(new Uri("http://192.168.18.106"), config.EnderecoPS3);
        Assert.Equal(@"D:\Backups\PS3\", config.PastaRaiz);
        Assert.Equal("00000006", Assert.Single(config.Perfis));
        Assert.Equal(30, config.TimeoutSegundos);
        Assert.Equal(3, config.LimiteQuarentena);
        Assert.True(config.IncluirXmbEXmlhost);
        Assert.Equal("/dev_hdd0/tmp/wm_config.bin", Assert.Single(config.ArquivosWebMan));
        Assert.Equal(Arquivo, Assert.Single(_pasta.GetFiles()).FullName);
    }

    [Fact]
    public void JsonAnteriorIncluiPersonalizacaoPorPadraoEReservaODestinoDaPasta()
    {
        Configuracao.Carregar(Arquivo);
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Arquivo))!.AsObject();
        json.Remove("IncluirXmbEXmlhost");
        File.WriteAllText(Arquivo, json.ToJsonString());
        Assert.True(Configuracao.Carregar(Arquivo).IncluirXmbEXmlhost);
        json["ArquivosWebMan"]!.AsArray().Add("/dev_hdd0/outro/DEV_HDD0-XMLHOST");
        File.WriteAllText(Arquivo, json.ToJsonString());
        Assert.Throws<InvalidDataException>(() => Configuracao.Carregar(Arquivo));
        json["IncluirXmbEXmlhost"] = false;
        File.WriteAllText(Arquivo, json.ToJsonString());
        Assert.False(Configuracao.Carregar(Arquivo).IncluirXmbEXmlhost);
    }

    [Fact]
    public void LimiteOpcionalPreservaConfiguracaoAntigaERecusaRetencaoInvalida()
    {
        Configuracao.Carregar(Arquivo);
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Arquivo))!.AsObject();
        json.Remove("LimiteQuarentena");
        File.WriteAllText(Arquivo, json.ToJsonString());
        Assert.Equal(3, Configuracao.Carregar(Arquivo).LimiteQuarentena);
        json["LimiteQuarentena"] = 0;
        File.WriteAllText(Arquivo, json.ToJsonString());
        Assert.Throws<InvalidDataException>(() => Configuracao.Carregar(Arquivo));
    }

    [Fact]
    public void PastaRaizNulaGeraErroDeConfiguracaoSemAlterarJson()
    {
        Configuracao.Carregar(Arquivo);
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Arquivo))!.AsObject();
        json["PastaRaiz"] = null;
        var texto = json.ToJsonString();
        File.WriteAllText(Arquivo, texto);
        Assert.Contains("PastaRaiz", Assert.Throws<InvalidDataException>(() => Configuracao.Carregar(Arquivo)).Message);
        Assert.Equal(texto, File.ReadAllText(Arquivo));
    }

    [Fact]
    public void NormalizaPastaRaizERecusaArquivosComMesmoDestino()
    {
        Configuracao.Carregar(Arquivo);
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Arquivo))!.AsObject();
        json["PastaRaiz"] = Path.Combine(_pasta.FullName, "teste", "..", "destino");
        File.WriteAllText(Arquivo, json.ToJsonString());
        Assert.Equal(Path.Combine(_pasta.FullName, "destino"), Configuracao.Carregar(Arquivo).PastaRaiz);
        json["ArquivosWebMan"]!.AsArray().Add("/dev_hdd0/outro/WM_CONFIG.BIN");
        File.WriteAllText(Arquivo, json.ToJsonString());
        Assert.Throws<InvalidDataException>(() => Configuracao.Carregar(Arquivo));
    }

    [Fact]
    public void NaoAlteraJsonComChavesDuplicadasInseridasDuranteADescoberta()
    {
        var config = Configuracao.Carregar(Arquivo);
        var texto = File.ReadAllText(Arquivo).TrimEnd()[..^1] + ",\"Extras\":{\"A\":1,\"A\":2}}";
        File.WriteAllText(Arquivo, texto);

        Assert.Throws<JsonException>(() => config.SalvarEndereco(new Uri("http://192.168.18.108")));
        Assert.Equal(texto, File.ReadAllText(Arquivo));
        Assert.Empty(_pasta.GetFiles("*.tmp"));
    }

    [Fact]
    public void PreservaEnderecoDetectadoNoJsonGeradoAoCarregarNovamente()
    {
        var detectado = new Uri("http://192.168.18.108");
        Configuracao.Carregar(Arquivo).SalvarEndereco(detectado);
        var original = File.ReadAllBytes(Arquivo);

        Assert.Equal(detectado, Configuracao.Carregar(Arquivo).EnderecoPS3);
        Assert.Equal(original, File.ReadAllBytes(Arquivo));
        Assert.Empty(_pasta.GetFiles("*.tmp"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    public void NaoSubstituiJsonExistenteMalformado(string conteudo)
    {
        File.WriteAllText(Arquivo, conteudo);

        Assert.Throws<JsonException>(() => Configuracao.Carregar(Arquivo));
        Assert.Equal(conteudo, File.ReadAllText(Arquivo));
        Assert.Empty(_pasta.GetFiles("*.tmp"));
    }

    [Theory]
    [InlineData("00000006", "/dev_hdd0/tmp/wm_config.bin", true)]
    [InlineData("00000006", "/shutdown.ps3", false)]
    [InlineData("00000006", "/dev_hdd0/../mount.ps3", false)]
    [InlineData("00000006", "/dev_hdd0/tmp/copy.ps3", false)]
    [InlineData("00000006", "//externo/dev_hdd0/tmp/wm_config.bin", false)]
    [InlineData("../teste", "/dev_hdd0/tmp/wm_config.bin", false)]
    public void ValidaOrigensAntesDeFazerRequisicoes(string perfil, string rota, bool valida)
    {
        File.WriteAllText(Arquivo, JsonSerializer.Serialize(new
        {
            EnderecoPS3 = "http://192.168.18.106",
            PastaRaiz = Path.GetTempPath(),
            Perfis = new[] { perfil },
            TimeoutSegundos = 30,
            ArquivosWebMan = new[] { rota }
        }));

        if (valida)
            Assert.Equal(rota, Assert.Single(Configuracao.Carregar(Arquivo).ArquivosWebMan));
        else
            Assert.Throws<InvalidDataException>(() => Configuracao.Carregar(Arquivo));
    }

    public void Dispose() => _pasta.Delete(recursive: true);
}
