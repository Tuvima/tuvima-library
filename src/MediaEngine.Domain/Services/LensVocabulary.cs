namespace MediaEngine.Domain.Services;

/// <summary>Local retrieval clues shared by adaptation alignment and Notebook edition review.</summary>
public static class LensVocabulary
{
    public static string LanguageCode(string? tag) => tag?.Trim().ToLowerInvariant().Split('-', '_')[0] switch
    {
        "eng" => "en",
        "spa" => "es",
        "fra" or "fre" => "fr",
        "deu" or "ger" => "de",
        "ita" => "it",
        "por" => "pt",
        "jpn" => "ja",
        "kor" => "ko",
        "zho" or "chi" => "zh",
        "rus" => "ru",
        "ara" => "ar",
        "nld" or "dut" => "nl",
        "hin" => "hi",
        null or "und" or "mul" or "zxx" or "unknown" => "",
        var code => code
    };

    // Deliberately small English action families. These are retrieval clues,
    // never evidence that two events have the same outcome or participants.
    public static string Key(string word) => word switch
    {
        "save" or "saved" or "rescued" or "rescue" or "saving" => "@rescue",
        "escape" or "escaped" or "flee" or "fled" or "escaping" => "@escape",
        "steal" or "stole" or "stolen" or "stealing" => "@steal",
        "kill" or "killed" or "murder" or "murdered" or "slain" or "slew" => "@kill",
        "burned" or "burn" or "burnt" or "burning" => "@burn",
        "abandon" or "abandoned" or "deserted" => "@abandon",
        "conceal" or "concealed" or "hid" or "hidden" or "hide" => "@hide",
        "destroy" or "destroyed" or "wrecked" => "@destroy",
        "kidnap" or "kidnapped" or "abducted" => "@abduct",
        "arrest" or "arrested" or "captured" or "capture" => "@capture",
        "returned" or "return" or "returning" => "@return",
        "discover" or "discovered" or "found" or "find" => "@find",
        "warn" or "warned" or "warning" => "@warn",
        "promised" or "promise" or "swore" or "vowed" => "@promise",
        "ship" or "boat" or "vessel" => "ship",
        "harbour" or "port" or "harbor" => "harbor",
        "sunrise" or "dawn" or "daybreak" => "dawn",
        "sunset" or "dusk" or "nightfall" => "dusk",
        "child" or "kid" => "child",
        "letter" or "message" or "note" => "letter",
        "road" or "street" => "road",
        "house" or "home" => "house",
        "with" or "from" or "that" or "this" or "they" or "them" or "their" or "there" or
        "were" or "have" or "what" or "when" or "where" or "your" or "would" or "will" or
        "could" or "some" or "then" or "been" or "about" or "just" or "into" or "after" or
        "before" or "beside" or "near" or "said" or "only" or "more" or "than" or "through" => "",
        _ => word.Length is >= 4 and <= 60 ? word : ""
    };

    public static bool Negative(string word) =>
        word is "no" or "not" or "never" or "without" or "cannot" or "wont" or "cant" ||
        word is "didnt" or "doesnt" or "dont" or "couldnt" or "wouldnt" or "wasnt" or "isnt" or "shouldnt";

    // Language-scoped retrieval concepts, never translated excerpts. Each row
    // is English, Spanish, French, German, Italian and Portuguese respectively.
    private static readonly Dictionary<(string Language, string Word), string> Concepts = BuildConcepts();

    private static Dictionary<(string, string), string> BuildConcepts(bool notebook = false)
    {
        var map = new Dictionary<(string, string), string>();
        string[] languages = ["en", "es", "fr", "de", "it", "pt"];
        void Add(string key, params string[] forms)
        {
            for (var i = 0; i < languages.Length; i++)
            {
                foreach (var form in forms[i].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    map.Add((languages[i], form), key);
                }
            }
        }
        Add("", "", "", "", "", "", "no");
        Add("never", "", "nunca jamás sin tampoco", "pas jamais sans aucun", "nicht nie kein keine ohne",
            "non mai senza", "não nunca sem jamais");
        Add("@rescue", "", "salvó salvar rescató rescatar", "sauvé sauvée sauver secouru", "rettete gerettet retten",
            "salvò salvato salvare", "salvou salvado resgatou");
        Add("@escape", "", "huyó escapó huyeron escaparon", "fui enfui échappé", "floh geflohen entkam",
            "fuggì fuggito scappò", "fugiu escapou");
        Add("@steal", "", "robó robado robaron", "volé dérobé", "stahl gestohlen", "rubò rubato", "roubou roubado");
        Add("@hide", "", "escondió ocultó escondido", "caché cachée dissimulé", "versteckte versteckt",
            "nascose nascosto", "escondeu ocultou");
        Add("@kill", "", "mató asesinó", "tué assassiné", "tötete getötet ermordet", "uccise ucciso", "matou assassinou");
        Add("@find", "", "encontró descubrió", "trouvé découvert", "fand gefunden", "trovò trovato", "encontrou descobriu");
        Add("@burn", "", "quemó incendió", "brûlé incendié", "verbrannt verbrannte", "bruciò bruciato", "queimou incendiou");
        Add("@return", "", "regresó volvió", "revenu retourné", "zurückgekehrt", "tornò tornato", "voltou retornou");
        Add("@warn", "", "advirtió avisó", "averti prévenu", "warnte gewarnt", "avvertì avvertito", "avisou alertou");
        Add("@capture", "", "capturó arrestó", "capturé arrêté", "gefangen verhaftet", "catturò arrestò", "capturou prendeu");
        Add("dawn", "", "amanecer alba", "aube laube", "morgengrauen sonnenaufgang", "alba allalba", "amanhecer alvorada");
        Add("dusk", "", "anochecer atardecer", "crépuscule", "sonnenuntergang", "tramonto", "anoitecer");
        Add("lighthouse", "beacon", "faro", "phare", "leuchtturm", "faro", "farol");
        Add("sailor", "seaman mariner", "marinero marinera", "marin", "seemann matrose", "marinaio", "marinheiro");
        Add("ship", "", "barco nave buque", "bateau navire", "schiff boot", "nave barca", "barco navio");
        Add("harbor", "", "puerto", "", "hafen", "porto", "porto");
        Add("letter", "", "carta mensaje", "lettre", "brief nachricht", "lettera messaggio", "carta mensagem");
        Add("silver", "", "plata", "argent dargent", "silber silbernen", "argento dargento", "prata");
        Add("child", "", "niño niña", "enfant lenfant", "kind", "bambino bambina", "criança");
        Add("bridge", "", "puente", "pont", "brücke", "ponte", "ponte");
        Add("castle", "fortress", "castillo fortaleza", "château forteresse", "burg schloss", "castello", "castelo");
        Add("forest", "woods", "bosque", "forêt", "wald", "foresta bosco", "floresta bosque");
        Add("river", "", "río", "rivière fleuve", "fluss", "fiume", "rio");
        Add("station", "", "estación", "gare", "bahnhof", "stazione", "estação");
        Add("midnight", "", "medianoche", "minuit", "mitternacht", "mezzanotte", "");
        Add("crown", "", "corona", "couronne", "krone", "corona", "coroa");
        Add("jewel", "gem gemstone", "joya", "bijou", "juwel", "gioiello", "joia");
        Add("sword", "", "espada", "épée lépée", "schwert", "spada", "espada");
        Add("dragon", "", "dragón", "", "drache drachen", "drago", "dragão");
        if (notebook)
        {
            // Keep the additional prose vocabulary out of subtitle scoring.
            Add("@read", "read reread", "leyó leyeron", "lu relu", "las gelesen", "lesse letto", "leu lido");
            Add("@write", "wrote written penned", "escribió escrito", "écrit rédigé", "schrieb geschrieben", "scrisse scritto", "escreveu escrito");
            Add("@open", "opened", "abrió abierto", "ouvert ouverte", "öffnete geöffnet", "aprì aperto", "abriu aberto");
            Add("@close", "closed shut", "cerró cerrado", "fermé fermée", "geschlossen", "chiuse chiuso", "fechou fechado");
            Add("@lose", "lost misplaced", "perdió perdido", "perdu perdue", "verlor verloren", "perse perso", "perdeu perdido");
            Add("mother", "mom mum", "madre mamá", "mère maman", "mutter", "madre mamma", "mãe");
            Add("father", "dad", "padre papá", "père papa", "vater", "padre papà", "pai");
            Add("brother", "", "hermano", "frère", "bruder", "fratello", "irmão");
            Add("sister", "", "hermana", "sœur", "schwester", "sorella", "irmã");
            Add("train", "", "tren", "train", "zug", "treno", "trem comboio");
            Add("window", "", "ventana", "fenêtre", "fenster", "finestra", "janela");
            Add("door", "", "puerta", "porte", "tür", "porta", "porta");
            Add("key", "", "llave", "clé clef", "schlüssel", "chiave", "chave");
            Add("book", "", "libro", "livre", "buch", "libro", "livro");
            Add("diary", "journal", "diario", "journal", "tagebuch", "diario", "diário");
            Add("house", "home", "casa", "maison", "haus hause", "casa", "casa");
            Add("school", "", "escuela", "école lécole", "schule", "scuola", "escola");
            Add("hospital", "", "hospital", "hôpital lhôpital", "krankenhaus", "ospedale lospedale", "hospital");
            Add("morning", "", "mañana", "matin", "morgen", "mattina", "manhã");
            Add("evening", "", "anochecida", "soir", "abend", "sera", "entardecer");
        }
        return map;
    }

    // Preserve token offsets for reader placement and checksums. Reduce
    // idioms before scoring so a phrase cannot inflate the evidence count.
    public static string[] SceneWords(string[] words, string language)
    {
        var result = new string[words.Length];
        for (var i = 0; i < words.Length; i++)
        {
            var word = words[i];
            if (language == "pt" && word == "meia" && i + 1 < words.Length && words[i + 1] == "noite")
            {
                result[i] = "midnight";
                result[++i] = "";
                continue;
            }
            if (language is "" or "en" && i + 1 < words.Length)
            {
                var concept = (word, words[i + 1]) switch
                {
                    ("first", "light") => "dawn",
                    ("night", "fell") => "dusk",
                    ("got" or "slipped" or "ran" or "broke", "away") or ("broke", "free") => "@escape",
                    ("made", "off") when i + 2 < words.Length && words[i + 2] == "with" => "@steal",
                    ("stashed" or "tucked", "away") => "@hide",
                    ("came" or "went", "back") => "@return",
                    ("set", "fire") => "@burn",
                    ("tracked", "down") or ("came", "across") => "@find",
                    _ => null
                };
                if (concept != null)
                {
                    result[i] = concept;
                    result[++i] = "";
                    continue;
                }
            }
            result[i] = Concepts.GetValueOrDefault((language == "" ? "en" : language, word), word);
        }
        return result;
    }

    // Notebook can compare the same local clues without using subtitle
    // timings or treating an arbitrary word as a translated concept.
    private static readonly Dictionary<(string Language, string Word), string> Prose = BuildConcepts(notebook: true);
    private static readonly HashSet<string> SceneConcepts = Prose.Values
        .Where(k => k is not ("" or "never")).ToHashSet(StringComparer.Ordinal);

    public static string[]? PassageConcepts(string[] words, string language)
    {
        if (language is not ("" or "en" or "es" or "fr" or "de" or "it" or "pt"))
        {
            return null;
        }
        var mapped = SceneWords(words, language);
        var clues = new List<string>();
        for (var i = 0; i < mapped.Length; i++)
        {
            var word = mapped[i];
            if (word.Length > 0 && word.All(char.IsDigit))
            {
                clues.Add("#" + word);
                continue;
            }
            if (Negative(word) || word is "ni" or "ningún" or "ninguna" or "ninguno" or "ne" or "keinen" or "keinem" or "keiner")
            {
                return null;
            }
            if (word == words[i] && Prose.TryGetValue((language == "" ? "en" : language, word), out var meaning))
            {
                word = meaning;
            }
            else if (language is not ("" or "en") && word == words[i])
            {
                continue;
            }
            var key = word == "key" ? word : Key(word);
            if (key.StartsWith('@') || SceneConcepts.Contains(key))
            {
                clues.Add(key);
            }
        }
        return clues.ToArray();
    }
}
