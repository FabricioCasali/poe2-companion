using PoeCompanion.Service.Gems;

namespace PoeCompanion.Tests;

/// <summary>
/// Mapa bilíngue de nomes de gema: resolve EN↔PT↔id, exibe no idioma pedido e cai no inglês quando o
/// PT ainda não foi preenchido (o "slot" do i18n de gemas).
/// </summary>
public class GemNamesTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "poe2-gemnames-tests", Guid.NewGuid().ToString("N"));

    public GemNamesTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { } }

    // Um Gems.lua mínimo no formato do PoB: uma skill (com PT) e um suporte (sem PT).
    private GemNames Build(string ptForIceNova)
    {
        var lua = Path.Combine(_dir, "Gems.lua");
        // Tags UMA POR LINHA, como no Gems.lua real (o GemCatalog detecta support/grants_active_skill por linha).
        File.WriteAllText(lua, """
        return {
        	["Metadata/Items/Gems/SkillGemIceNova"] = {
        		name = "Ice Nova",
        		tags = {
        			grants_active_skill = true,
        			cold = true,
        		},
        		gemType = "Spell",
        		tagString = "Cold",
        	},
        	["Metadata/Items/Gems/SkillGemSupportAddedCold"] = {
        		name = "Added Cold Damage",
        		tags = {
        			support = true,
        			cold = true,
        		},
        		gemType = "Support",
        		tagString = "Cold",
        	},
        }
        """);
        var json = Path.Combine(_dir, "gem-names.json");
        File.WriteAllText(json, $$"""
        {
          "_comment": "teste",
          "ice-nova": { "en": "Ice Nova", "pt": "{{ptForIceNova}}" },
          "added-cold-damage": { "en": "Added Cold Damage", "pt": "" }
        }
        """);
        return new GemNames(new GemCatalog(lua), json);
    }

    [Fact]
    public void Display_prefersPt_whenFilled_elseFallsBackToEnglish()
    {
        var names = Build("Nova de Gelo");
        Assert.Equal("Nova de Gelo", names.Display("ice-nova", preferPt: true));
        Assert.Equal("Ice Nova", names.Display("ice-nova", preferPt: false));
        // Suporte sem PT → cai no inglês mesmo pedindo PT.
        Assert.Equal("Added Cold Damage", names.Display("added-cold-damage", preferPt: true));
    }

    [Fact]
    public void ResolvesNamesInBothDirections()
    {
        var names = Build("Nova de Gelo");
        Assert.Equal("ice-nova", names.ToId("Ice Nova"));
        Assert.Equal("ice-nova", names.ToId("Nova de Gelo"));   // pelo nome PT
        Assert.Equal("Ice Nova", names.ToEnglish("Nova de Gelo")); // PT → canônico EN (pra casar catálogo)
        Assert.Null(names.ToId("Gema Inexistente"));
    }

    [Fact]
    public void PtCount_countsOnlyFilled()
    {
        var names = Build("Nova de Gelo");
        Assert.Equal(2, names.Count);
        Assert.Equal(1, names.PtCount); // só Ice Nova tem PT
    }
}
