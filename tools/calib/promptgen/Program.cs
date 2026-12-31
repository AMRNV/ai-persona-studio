// Builds the prompt the app would send, with the real PromptBuilder, for a test character from
// characters.json and a recipe given on the command line. Prints the positive prompt, then the negative.
//   dotnet run -- maya "{character} taking a gym mirror selfie" "full body mirror selfie, phone covering face" [notes]
using System.Text.Json;
using PersonaStudio.Application.Generation;
using PersonaStudio.Domain.Characters;
using PersonaStudio.Domain.Common;
using PersonaStudio.Domain.Content;
using PersonaStudio.Domain.Niches;

if (args.Length < 2)
{
    Console.Error.WriteLine("usage: promptgen CHARACTER \"scene template\" [\"framing\"] [\"operator notes\"]");
    return 2;
}

var path = Path.Combine(AppContext.BaseDirectory, "characters.json");
var all = JsonSerializer.Deserialize<Dictionary<string, TestCharacter>>(File.ReadAllText(path), Json.Options)!;
if (!all.TryGetValue(args[0], out var c))
{
    Console.Error.WriteLine($"Unknown character '{args[0]}'. Known: {string.Join(", ", all.Keys)}");
    return 2;
}

var character = Character.Create(c.Name, c.Age, c.TimeZone, Enum.Parse<PersonaMode>(c.Mode));
var look = character.AddAppearanceVersion(new DateOnly(2026, 1, 1), c.Description);
look.SetFixedTraits(c.FixedTraits);
look.SetModels(Environment.GetEnvironmentVariable("CALIB_MODEL") ?? "qwen-image-2512-fp8", []);
foreach (var (name, value) in c.Dimensions)
{
    character.SetDimension(ArchetypeDimension.Create(name, "", [value]), value);
}

var template = args[1];
var framing = args.Length > 2 ? args[2] : "";
var notes = args.Length > 3 ? args[3] : null;
var recipe = Recipe.Create("calib", ContentType.FeedPost, template, null, framing, [], [], 1, Explicitness.SfwOnly, [Platform.Instagram], Environment.GetEnvironmentVariable("CALIB_WORKFLOW") ?? "qwen-image-v1");
var spec = PromptBuilder.Build(new PromptInputs(character, new DateOnly(2027, 1, 15), recipe, template, Platform.Instagram, null, null, [], new Dictionary<Guid, bool>(), notes), new Random(1));
Console.WriteLine(spec.Positive);
Console.WriteLine(spec.Negative);
Console.Error.WriteLine($"crop_face={(spec.FaceOutOfShot ? "true" : "false")}");
return 0;

internal sealed record TestCharacter(string Name, int Age, string TimeZone, string Mode, string Description, string[] FixedTraits, Dictionary<string, string> Dimensions);

internal static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}
