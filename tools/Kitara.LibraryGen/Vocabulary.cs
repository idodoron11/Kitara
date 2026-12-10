namespace Kitara.LibraryGen;

/// <summary>The words generated Tracks are made of.</summary>
internal static class Vocabulary
{
    public static readonly string MusicRoot = OperatingSystem.IsWindows() ? @"M:\Music" : "/media/music";

    public static readonly char[] UnsafeFileNameCharacters = ['\\', '/', ':', '*', '?', '"', '<', '>', '|'];

    public static readonly string[] FirstNames =
    [
        "Aaron", "Abigail", "Adam", "Adele", "Alan", "Alice", "Amelia", "Amy", "Andrew", "Angela", "Anna", "Arthur",
        "Ben", "Bill", "Billy", "Bob", "Bonnie", "Brian", "Bruce", "Carla", "Carol", "Charles", "Chris", "Claire",
        "Daniel", "David", "Dexter", "Diana", "Dolly", "Donna", "Edward", "Elena", "Eliza", "Ella", "Elton", "Emma",
        "Eric", "Etta", "Felix", "Frank", "Gary", "George", "Gina", "Grace", "Hank", "Harry", "Hazel", "Hugo",
        "Ian", "Iris", "Isaac", "Jack", "James", "Jane", "Janet", "Jason", "Jeff", "Jenny", "Jim", "Joan", "John",
        "Jonah", "Joni", "Julia", "Karen", "Kate", "Kira", "Laura", "Leo", "Leonard", "Lily", "Linda", "Lou",
        "Lucy", "Marc", "Maria", "Marvin", "Mary", "Maya", "Michael", "Miles", "Nancy", "Neil", "Nico", "Nina",
        "Oliver", "Omar", "Otis", "Patti", "Paul", "Peter", "Petra", "Ray", "Rita", "Robert", "Rosa", "Ruby",
        "Sam", "Sarah", "Simon", "Sophie", "Stevie", "Sue", "Tara", "Tom", "Tony", "Tracy", "Van", "Victor",
        "Wes", "Whitney", "Will", "Wynton", "Yoko", "Zoe",
    ];

    public static readonly string[] LastNames =
    [
        "Adams", "Allen", "Arden", "Baker", "Bell", "Bennett", "Berry", "Black", "Brooks", "Brown", "Burke", "Byrne",
        "Campbell", "Carter", "Cash", "Clark", "Cole", "Collins", "Cooper", "Davis", "Dean", "Diaz", "Dixon",
        "Edwards", "Evans", "Field", "Fisher", "Fleming", "Ford", "Foster", "Fox", "Gardner", "Gibson", "Gordon",
        "Graham", "Grant", "Gray", "Green", "Grey", "Hale", "Hall", "Harper", "Harris", "Hart", "Hayes", "Hill",
        "Holland", "Howard", "Hughes", "Hunt", "Jackson", "James", "Jenkins", "Johnson", "Jones", "Kelly", "Kennedy",
        "Kerr", "King", "Knight", "Lane", "Lee", "Lewis", "Lind", "Lowe", "Lund", "Marsh", "Martin", "Mason",
        "Miller", "Mitchell", "Moon", "Moore", "Morgan", "Morris", "Murphy", "Nash", "Nelson", "Owens", "Palmer",
        "Parker", "Perry", "Phillips", "Pike", "Porter", "Price", "Quinn", "Reed", "Reyes", "Rhodes", "Rice",
        "Richards", "Roberts", "Rogers", "Ross", "Russell", "Ryan", "Scott", "Shaw", "Simmons", "Stone", "Sullivan",
        "Taylor", "Thomas", "Torres", "Turner", "Vale", "Voss", "Walker", "Ward", "Watson", "Webb", "Wells",
        "West", "White", "Williams", "Wilson", "Wood", "Wright", "Young",
    ];

    public static readonly string[] AccentedArtists =
    [
        "Björk", "Sigur Rós", "Motörhead", "Mötley Crüe", "Beyoncé", "Café Tacvba", "Héroes del Silencio",
        "Céline Dion", "Édith Piaf", "Mylène Farmer", "Zaz Hélène", "Os Mutantes São Paulo", "Rosalía",
        "Ásgeir", "Jóhann Jóhannsson", "Ólafur Arnalds", "Françoise Hardy", "Antônio Carlos Jobim", "Lykke Lì",
        "Röyksopp", "Kraftwerk Düsseldorf", "Die Ärzte", "Dvořák Quartet", "Łukasz Żal", "Ewa Demarczyk",
        "Αλκίνοος Ιωαννίδης", "Кино", "Сплин", "Земфира",
    ];

    public static readonly string[] HebrewFirst =
    [
        "איה", "גיל", "אביגיל", "יהלי", "אלמה", "שלום", "אריק", "מתי", "יהודית", "נועה", "עידן", "ריטה", "שלמה", "דני",
        "רונה", "אסף", "יובל", "מאיר", "חוה", "נתן", "קרן", "ברי", "עומר", "שרית", "אהוד", "הדג", "מירי", "אביב",
    ];

    public static readonly string[] HebrewLast =
    [
        "כורם", "בר הדס", "רוז", "סובול", "גוב", "חנוך", "איינשטיין", "כספי", "רביץ", "קירל", "רייכל", "ארצי", "גרוניך",
        "סחרוף", "בנאי", "אמיר", "גפן", "אבידן", "בוזגלו", "חדד", "ברנע", "מסיקה", "לוי", "כהן", "אלמגור", "פרץ",
    ];

    public static readonly string[] HebrewWords =
    [
        "עכשיו", "זה", "ברור", "מלחמה", "יומיומית", "בסוף", "אתה", "תחזור", "אליי", "מלון", "טנגו", "סוף", "האהבה",
        "באש", "המגדל", "שירים", "לילה", "ים", "שמש", "ירושלים", "של", "זהב", "בית", "קטן", "בערבה", "רוח", "גשם",
        "אור", "חלום", "דרך", "הביתה", "יפה", "שלי", "עוד", "יום", "אחד", "לב", "שקט", "מים", "שיר", "ילדה",
        "תל", "אביב", "בוקר", "טוב", "עיר", "חופשי", "כמו", "ציפור", "אהבה", "ראשונה", "פרח", "הלבן",
    ];

    public static readonly string[] JapaneseArtists =
    [
        "宇多田ヒカル", "坂本龍一", "椎名林檎", "久石譲", "山下達郎", "竹内まりや", "中島みゆき", "細野晴臣", "大貫妙子", "あいみょん",
    ];

    public static readonly string[] JapaneseWords =
    [
        "夜", "空", "海", "風", "花", "雨", "夢", "光", "月", "桜", "東京", "季節", "君", "恋", "道", "星",
    ];

    public static readonly string[] Adjectives =
    [
        "Big", "Red", "Black", "Silver", "Quiet", "Golden", "Paper", "Glass", "Velvet", "Electric", "Hollow",
        "Northern", "Wild", "Lonely", "Midnight", "Broken", "Crystal", "Neon", "Purple", "Frozen", "Burning",
        "Distant", "Gentle", "Hidden", "Iron", "Lost", "Lucky", "Modern", "Pale", "Royal", "Rusty", "Savage",
        "Secret", "Silent", "Simple", "Sleepy", "Strange", "Sweet", "Twin", "Violet", "Western", "Young",
    ];

    public static readonly string[] Nouns =
    [
        "Machine", "Rivers", "Coffee", "Sparrows", "Lanterns", "Harbour", "Engines", "Orchard", "Tides", "Saints",
        "Echoes", "Wolves", "Hearts", "Signals", "Animals", "Arrows", "Avenue", "Bandits", "Bees", "Birds",
        "Brothers", "Cathedral", "Circus", "Clouds", "Comets", "Crows", "Daughters", "Diamonds", "Doors", "Dreamers",
        "Embers", "Foxes", "Gardens", "Ghosts", "Giants", "Horses", "Islands", "Kings", "Lions", "Lovers",
        "Magnets", "Mirrors", "Monkeys", "Mountains", "Owls", "Pilots", "Pistols", "Planets", "Prophets", "Radios",
        "Ravens", "Rebels", "Riders", "Rockets", "Sailors", "Shadows", "Sisters", "Smiths", "Stars", "Strangers",
        "Strokes", "Swans", "Thieves", "Tigers", "Trains", "Valleys", "Waves", "Wheels", "Whales", "Wires",
    ];

    public static readonly string[] Genres =
    [
        "Rock", "Pop", "Indie", "Alternative", "Jazz", "Blues", "Soul", "R&B", "Hip-Hop", "Rap", "Electronic",
        "House", "Techno", "Ambient", "Folk", "Country", "Classical", "Opera", "Soundtrack", "Reggae", "Ska",
        "Punk", "Metal", "Hard Rock", "Progressive Rock", "Psychedelic", "Funk", "Disco", "Latin", "Bossa Nova",
        "World", "Singer/Songwriter", "Gospel", "New Age", "Trip-Hop", "Drum & Bass", "Dubstep", "K-Pop", "J-Pop",
        "Mizrahi", "Israeli Rock", "Chanson", "Fado", "Flamenco", "Bluegrass", "Swing", "Big Band", "Lo-Fi",
    ];

    public static readonly string[] TitleWords =
    [
        "a", "about", "after", "again", "ain't", "all", "alone", "always", "and", "angel", "another", "around",
        "away", "baby", "back", "bad", "beautiful", "before", "believe", "better", "between", "big", "bird", "bitter",
        "black", "blue", "body", "boy", "break", "breathe", "bright", "brother", "burn", "call", "can't", "cherry",
        "city", "close", "cold", "come", "crazy", "cry", "dance", "dancing", "dark", "day", "days", "dead", "dear",
        "down", "dream", "dreams", "drive", "eyes", "face", "fall", "falling", "feel", "fire", "first", "fly",
        "for", "forever", "free", "friend", "from", "game", "get", "girl", "give", "go", "going", "gold", "golden",
        "gone", "good", "goodbye", "got", "green", "hands", "happy", "head", "hear", "heart", "heaven", "hello",
        "her", "here", "hey", "high", "hill", "hold", "home", "hope", "hot", "hour", "house", "how", "hurt", "hush",
        "I", "I'm", "if", "in", "into", "it", "it's", "just", "keep", "kids", "kiss", "know", "lady", "last",
        "lean", "leave", "let", "life", "light", "like", "little", "live", "lonely", "long", "look", "lost", "love",
        "lovely", "lover", "low", "mad", "make", "man", "me", "midnight", "mind", "mine", "miss", "money", "moon",
        "morning", "mother", "my", "need", "never", "new", "night", "no", "nothing", "now", "ocean", "of", "off",
        "oh", "old", "on", "one", "only", "open", "out", "over", "paradise", "park", "people", "play", "please",
        "rain", "ready", "real", "red", "remember", "ride", "right", "river", "road", "rock", "roll", "run",
        "sad", "save", "say", "sea", "see", "shadow", "shine", "show", "sky", "slow", "smile", "so", "some",
        "something", "song", "soul", "stand", "star", "stars", "stay", "steal", "stop", "story", "street", "summer",
        "sun", "sunshine", "sweet", "take", "talk", "taste", "tears", "tell", "the", "things", "think", "this",
        "time", "to", "together", "tomorrow", "tonight", "too", "train", "true", "try", "turn", "two", "under",
        "up", "wait", "wake", "walk", "want", "war", "water", "way", "we", "white", "why", "wild", "wind", "wish",
        "with", "without", "woman", "won't", "world", "yeah", "yesterday", "you", "young", "your", "Tokyo", "AVA",
        "WAVE", "Valley", "Yellow", "Tower", "Fever", "Velvet", "Avenue",
    ];
}
