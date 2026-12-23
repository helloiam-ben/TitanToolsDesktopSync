using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using TitanToolsDesktopSync;

record Profile(string Id, string Name);
record Exported(long SnapshotAt, string? Recipes, SkillReportRow[] Skills, string? Loot);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Profile[]))]
[JsonSerializable(typeof(Exported))]
internal partial class ExportJson : JsonSerializerContext {}

internal static class ExportTool {
    private static int Main(string[] args) {
        try {
            Console.OutputEncoding = new UTF8Encoding(false);
            if (args.Length == 2 && args[0] == "profiles") {
                var chosen = new RecipeCache(args[1], false);
                var profiles = chosen.Characters().Select(profile => new Profile(profile.Id, profile.Name)).ToArray();
                Console.WriteLine(JsonSerializer.Serialize(profiles, ExportJson.Default.ProfileArray));
                return 0;
            }

            if (args.Length != 4 || args[0] != "export" || (args[3] != "owned" && args[3] != "guild"))
                return 2;

            var cache = new RecipeCache(args[1], true);
            var characters = cache.Characters();
            string? owner = args[2].Length > 0 ? args[2] : characters.Length == 1 ? characters[0].Id : null;
            if (owner != null && !characters.Any(character => character.Id == owner))
                throw new InvalidDataException("The selected character is missing from the save. Check Change Setup.");
            if (owner == null && characters.Length > 1)
                throw new InvalidDataException("Select a character in Change Setup.");

            bool includeGuild = args[3] == "guild";
            string? recipes = null;
            SkillReportRow[] skills = Array.Empty<SkillReportRow>();
            if (owner != null) {
                recipes = cache.Export(owner, out _, includeGuild, allowEmpty: true);
                skills = cache.ExportSkills(owner, includeGuild);
            }
            var export = new Exported(cache.SnapshotAt, recipes, skills, cache.ExportLoot());
            Console.WriteLine(JsonSerializer.Serialize(export, ExportJson.Default.Exported));
            return 0;
        } catch (InvalidDataException error) {
            Console.Error.WriteLine(error.Message);
        } catch (DecoderFallbackException) {
            Console.Error.WriteLine("The TitanTools save contains invalid text.");
        } catch (IOException) {
            Console.Error.WriteLine("The TitanTools save could not be read. Wait for WoW to finish saving and check the chosen account.");
        } catch (UnauthorizedAccessException) {
            Console.Error.WriteLine("macOS could not read your TitanTools save. Check its location and permissions.");
        }
        return 1;
    }
}
