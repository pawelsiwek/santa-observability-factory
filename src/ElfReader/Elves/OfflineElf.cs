namespace ElfReader.Elves;

/// <summary>
/// Deterministic stand-in used when no Azure OpenAI endpoint is configured (local compose, integration test).
/// TODO(decision): HANDOFF says local AI calls go to Foundry; this keeps `docker compose up` working without an Azure login.
/// </summary>
public sealed class OfflineElf : IElf
{
    private static readonly (string[] Keys, string Title, string Prompt)[] Catalog =
    [
        (["bicycle", "bike", "rower", "fahrrad", "sykkel", "bicicleta", "vélo"], "Red bicycle with a bell", "a small red children's bicycle with a silver bell, black tyres and a basket"),
        (["lego", "klocki", "bricks"], "A big box of building bricks", "a colourful box of plastic building bricks with a small castle built on top"),
        (["doll", "lalka", "puppe", "muñeca", "poupée"], "A doll with a yellow dress", "a soft fabric doll with braided hair and a yellow dress"),
        (["dino", "dinosaur", "dinozaur"], "Robot dinosaur that roars", "a green robot dinosaur toy with glowing eyes and silver joints"),
        (["book", "książk", "buch", "bok", "libro", "livre"], "A stack of dragon books", "a stack of three illustrated hardcover books with dragons on the covers"),
        (["skate", "łyżwy", "schlittschuh", "skøyter", "patines"], "White ice skates with laces", "a pair of white figure ice skates with long laces and shiny blades"),
        (["headphone", "słuchawki", "kopfhörer"], "Headphones with little anchors", "blue over-ear headphones decorated with small white anchors"),
        (["sled", "sanki", "schlitten", "kjelke", "trineo"], "A fast wooden sled", "a varnished wooden sled with red runners and a rope"),
        (["guitar", "gitar", "gitarre", "guitarra"], "A small guitar", "a small acoustic children's guitar in natural wood with six strings"),
        (["drum", "perkusj", "trommel", "batería"], "Drums, loud ones", "a small red drum kit with two drums, a cymbal and wooden sticks"),
        (["rocket", "rakiet", "rakete", "cohete"], "A rocket to visit the Moon", "a white and red toy rocket with three fins and round windows"),
        (["puppy", "dog", "pies", "piesek", "hund", "perro", "chien"], "A plush puppy", "a soft brown plush puppy with floppy ears and a red collar"),
        (["cat", "kot", "katze", "katt", "gato", "chat"], "A plush kitten", "a soft grey plush kitten with green eyes and a pink nose"),
        (["train", "pociąg", "zug", "tog", "tren"], "A wooden toy train", "a wooden toy train with three colourful wagons on a short track"),
        (["paint", "farby", "farben", "pinturas"], "Paints, all the colours", "a wooden box of watercolour paints with brushes in every colour"),
    ];

    private static readonly string[] Rude = ["stupid", "hate", "głup", "dumm", "idiot", "or else", "punish", "ukarz"];

    public Task<WorkOrder> ReadAsync(string letterText, CancellationToken ct)
    {
        var lower = letterText.ToLowerInvariant();
        var hit = Catalog.FirstOrDefault(c => c.Keys.Any(k => lower.Contains(k, StringComparison.Ordinal)));
        var (title, prompt) = hit.Title is null ? ("A cuddly teddy bear", "a soft honey-brown teddy bear with a red ribbon around its neck") : (hit.Title, hit.Prompt);
        var nice = Rude.Any(r => lower.Contains(r, StringComparison.Ordinal)) ? 0.2 : 0.9;
        var lang = lower.IndexOfAny(['ą', 'ę', 'ł', 'ż', 'ś']) >= 0 ? "pl" : lower.IndexOfAny(['ä', 'ö', 'ü', 'ß']) >= 0 ? "de"
            : lower.IndexOfAny(['ø', 'å', 'æ']) >= 0 ? "no" : lower.IndexOfAny(['ñ', '¿', '¡']) >= 0 ? "es" : "en";
        return Task.FromResult(new WorkOrder(title, prompt, nice, lang, "ok", "offline elf"));
    }
}
