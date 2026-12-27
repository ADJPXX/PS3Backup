using System.Text.Json;
using Xunit;

namespace PS3Backup.Tests;

public class ConfiguracaoTests
{
    [Theory]
    [InlineData("00000006", "/dev_hdd0/tmp/wm_config.bin", true)]
    [InlineData("00000006", "/shutdown.ps3", false)]
    [InlineData("00000006", "/dev_hdd0/../mount.ps3", false)]
    [InlineData("00000006", "/dev_hdd0/tmp/copy.ps3", false)]
    [InlineData("00000006", "//externo/dev_hdd0/tmp/wm_config.bin", false)]
    [InlineData("../teste", "/dev_hdd0/tmp/wm_config.bin", false)]
    public void ValidaOrigensAntesDeFazerRequisicoes(string perfil, string rota, bool valida)
    {
        var arquivo = Path.GetTempFileName();
        try
        {
            File.WriteAllText(arquivo, JsonSerializer.Serialize(new
            {
                EnderecoPS3 = "http://192.168.18.106",
                PastaRaiz = Path.GetTempPath(),
                Perfis = new[] { perfil },
                TimeoutSegundos = 30,
                ArquivosWebMan = new[] { rota }
            }));

            if (valida)
                Assert.Equal(rota, Assert.Single(Configuracao.Carregar(arquivo).ArquivosWebMan));
            else
                Assert.Throws<InvalidDataException>(() => Configuracao.Carregar(arquivo));
        }
        finally
        {
            File.Delete(arquivo);
        }
    }
}
