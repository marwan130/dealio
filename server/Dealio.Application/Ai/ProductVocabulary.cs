namespace Dealio.Application.Ai;

// Shared lexicon for the keyword parsers. Keeping brand and colour names in
// one place stops the attribute parser and the natural-language query parser
// from drifting apart.
public static class ProductVocabulary
{
    public static readonly string[] Brands =
    [
        "apple", "samsung", "sony", "google", "microsoft", "xiaomi", "huawei", "honor",
        "oneplus", "nothing", "motorola", "nokia", "oppo", "vivo", "realme", "asus",
        "acer", "lenovo", "dell", "hp", "msi", "razer", "logitech", "keychron", "corsair",
        "steelseries", "hyperx", "jbl", "bose", "beats", "soundcore", "anker", "belkin",
        "sandisk", "seagate", "western digital", "wd", "crucial", "kingston", "tp-link",
        "tplink", "netgear", "d-link", "ubiquiti", "ring", "arlo", "eufy", "roborock",
        "dyson", "philips", "bosch", "siemens", "lg", "panasonic", "sharp", "toshiba",
        "hisense", "tcl", "canon", "nikon", "fujifilm", "gopro", "dji", "nintendo",
        "playstation", "xbox", "garmin", "fitbit", "amazfit", "withings", "tile",
        "marshall", "sonos", "denon", "yamaha", "harman kardon", "elgato", "segway",
        "ninebot", "braun", "oral-b", "nespresso", "delonghi", "breville", "kitchenaid",
        "amazon",
    ];

    public static readonly string[] Colors =
    [
        "midnight", "space gray", "space grey", "natural titanium", "titanium gray",
        "titanium grey", "graphite", "obsidian", "flowy emerald", "emerald", "lavender",
        "sierra blue", "alpine green", "deep purple", "phantom black", "phantom white",
        "cream", "beige", "charcoal", "silver", "gold", "white", "black", "blue", "red",
        "green", "yellow", "pink", "purple", "grey", "gray", "orange", "brown", "navy",
        "teal", "mint", "coral", "bronze", "rose gold", "starlight", "chalk",
        "satin nickel", "carbon black", "eclipse gray", "nightfall black", "platinum",
    ];

    // Product families that imply a brand without naming it ("iphone" ->
    // Apple). Users search this way, and an exact brand filter is what makes
    // those queries precise. Longest keyword wins.
    public static readonly (string Keyword, string Brand)[] BrandKeywords =
    [
        ("iphone", "Apple"), ("ipad", "Apple"), ("macbook", "Apple"),
        ("airpods", "Apple"), ("apple watch", "Apple"),
        ("galaxy", "Samsung"), ("odyssey", "Samsung"),
        ("pixel", "Google"), ("surface", "Microsoft"), ("xbox", "Microsoft"),
        ("thinkpad", "Lenovo"), ("ideapad", "Lenovo"), ("yoga", "Lenovo"),
        ("xps", "Dell"), ("ultrasharp", "Dell"), ("alienware", "Dell"),
        ("playstation", "Sony"), ("ultragear", "LG"), ("bravia", "Sony"),
        ("airwrap", "Dyson"), ("v15 detect", "Dyson"), ("forerunner", "Garmin"),
        ("fitbit", "Fitbit"), ("amazfit", "Amazfit"), ("aspire", "Acer"),
        ("katana", "MSI"), ("strix", "ASUS"), ("spectre", "HP"),
        ("matepad", "Huawei"), ("magic6", "Honor"), ("soundcore", "Anker"),
        ("airfryer", "Philips"), ("vertuo", "Nespresso"), ("roborock", "Roborock"),
        ("deco", "TP-Link"), ("nighthawk", "Netgear"), ("emberton", "Marshall"),
        ("quietcomfort", "Bose"), ("deathadder", "Razer"), ("mx master", "Logitech"),
        ("keychron", "Keychron"), ("thinkpad", "Lenovo"),
    ];

    // Category names seeded by the API at startup (Program.cs). The query
    // parser is only allowed to emit one of these, so an LLM hallucination
    // cannot point search at a category that does not exist.
    public static readonly string[] Categories =
    [
        "Mobile Phones", "Laptops", "Tablets", "Audio", "TVs & Monitors",
        "Wearables", "Fashion", "Home Appliances", "Furniture", "Beauty", "General",
    ];

    // Query keyword -> category name as seeded by the API at startup. The
    // longest matching keyword wins, so "gaming laptop" beats "game".
    public static readonly (string Keyword, string Category)[] CategoryKeywords =
    [
        ("mobile phones", "Mobile Phones"),
        ("smartphone", "Mobile Phones"),
        ("phone", "Mobile Phones"),
        ("iphone", "Mobile Phones"),
        ("android phone", "Mobile Phones"),
        ("laptop", "Laptops"),
        ("notebook", "Laptops"),
        ("macbook", "Laptops"),
        ("ultrabook", "Laptops"),
        ("tablet", "Tablets"),
        ("ipad", "Tablets"),
        ("headphones", "Audio"),
        ("headphone", "Audio"),
        ("earbuds", "Audio"),
        ("earbud", "Audio"),
        ("airpods", "Audio"),
        ("speaker", "Audio"),
        ("soundbar", "Audio"),
        ("audio", "Audio"),
        ("television", "TVs & Monitors"),
        ("tv", "TVs & Monitors"),
        ("monitor", "TVs & Monitors"),
        ("oled tv", "TVs & Monitors"),
        ("smartwatch", "Wearables"),
        ("watch", "Wearables"),
        ("fitness band", "Wearables"),
        ("wearable", "Wearables"),
        ("vacuum", "Home Appliances"),
        ("air fryer", "Home Appliances"),
        ("airfryer", "Home Appliances"),
        ("coffee machine", "Home Appliances"),
        ("robot vacuum", "Home Appliances"),
        ("appliance", "Home Appliances"),
        ("shaver", "Beauty"),
        ("toothbrush", "Beauty"),
        ("hair dryer", "Beauty"),
        ("airwrap", "Beauty"),
        ("skincare", "Beauty"),
    ];
}
