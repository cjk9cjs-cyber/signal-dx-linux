namespace SignalDx.Geo;

/// <summary>
/// Country / territory identity for Band Activity transmitter flags.
/// UI prefers embedded PNG images (ISO code); emoji is a fallback only —
/// Windows often renders emoji flags as plain letters.
/// </summary>
public static class CountryFlag
{
    /// <summary>
    /// Flag emoji, optionally followed by a US/CA subdivision (e.g. "🇺🇸 IL").
    /// Prefer <see cref="ToIso"/> + PNG images in the UI.
    /// </summary>
    public static string From(string? country, string? state = null)
    {
        string? iso = ToIso(country, state);
        if (iso is null) return "";

        string flag = IsoToEmoji(iso);
        if (flag.Length == 0) return "";

        // Mainland USA / Canada: show subdivision after the national flag when we have it.
        if (!string.IsNullOrWhiteSpace(state) &&
            country is "USA" or "United States" or "Canada")
            return $"{flag} {state.Trim().ToUpperInvariant()}";

        return flag;
    }

    public static string IsoToEmoji(string? iso2)
    {
        if (string.IsNullOrWhiteSpace(iso2) || iso2.Length != 2)
            return "";
        char a = char.ToUpperInvariant(iso2[0]);
        char b = char.ToUpperInvariant(iso2[1]);
        if (a is < 'A' or > 'Z' || b is < 'A' or > 'Z')
            return "";
        return string.Concat(
            char.ConvertFromUtf32(a - 'A' + 0x1F1E6),
            char.ConvertFromUtf32(b - 'A' + 0x1F1E6));
    }

    /// <summary>Map CallsignCountry / UsState labels to ISO 3166-1 alpha-2.</summary>
    public static string? ToIso(string? country, string? state = null)
    {
        if (string.IsNullOrWhiteSpace(country))
            return null;

        // Territories often appear as Country from the prefix table.
        if (Aliases.TryGetValue(country.Trim(), out string? iso))
            return iso;

        return null;
    }

    /// <summary>
    /// Resolve a Wanted country value (ISO-2 like <c>AU</c>, or a country label like
    /// <c>Australia</c>) to ISO 3166-1 alpha-2. Two-letter codes are treated as ISO,
    /// never as a substring of a country name (so <c>AU</c> is Australia, not Austria).
    /// </summary>
    public static string? ResolveIso(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string t = value.Trim();

        if (Aliases.TryGetValue(t, out string? fromName))
            return fromName;

        if (t.Length == 2 &&
            char.IsAsciiLetter(t[0]) &&
            char.IsAsciiLetter(t[1]))
            return t.ToUpperInvariant();

        return null;
    }

    /// <summary>
    /// Image key under Assets/Flags. Same as <see cref="ToIso"/> except Scotland, which has its own flag
    /// (ISO stays GB so Wanted country matching is unchanged).
    /// </summary>
    public static string? ToFlagImageKey(string? country, string? state = null)
    {
        if (string.Equals(country?.Trim(), "Scotland", StringComparison.OrdinalIgnoreCase))
            return "gb-sct";
        return ToIso(country, state);
    }

    static readonly Dictionary<string, string> Aliases =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["USA"] = "US",
            ["United States"] = "US",
            ["Alaska"] = "US",
            ["Hawaii"] = "US",
            ["Puerto Rico"] = "PR",
            ["USVI"] = "VI",
            ["Guam"] = "GU",
            ["Mariana"] = "MP",
            ["Am Samoa"] = "AS",
            ["American Samoa"] = "AS",
            ["Navassa"] = "US",
            ["Desecheo"] = "PR",
            ["Baker"] = "UM",
            ["Johnston"] = "UM",
            ["Midway"] = "UM",
            ["Palmyra"] = "UM",
            ["Wake"] = "UM",
            ["Guantanamo"] = "US",

            ["Canada"] = "CA",
            ["Mexico"] = "MX",
            ["Japan"] = "JP",
            ["Ogasawara"] = "JP",
            ["England"] = "GB",
            ["Scotland"] = "GB",
            ["Wales"] = "GB",
            ["N Ireland"] = "GB",
            ["Isle of Man"] = "IM",
            ["Jersey"] = "JE",
            ["Guernsey"] = "GG",
            ["Germany"] = "DE",
            ["France"] = "FR",
            ["Spain"] = "ES",
            ["Balearic"] = "ES",
            ["Canary"] = "ES",
            ["Ceuta/Melilla"] = "ES",
            ["Portugal"] = "PT",
            ["Madeira"] = "PT",
            ["Azores"] = "PT",
            ["Italy"] = "IT",
            ["Sardinia"] = "IT",
            ["Sicily"] = "IT",
            ["Netherlands"] = "NL",
            ["Belgium"] = "BE",
            ["Luxembourg"] = "LU",
            ["Switzerland"] = "CH",
            ["Liechtenstein"] = "LI",
            ["Austria"] = "AT",
            ["Poland"] = "PL",
            ["Czech Rep"] = "CZ",
            ["Slovakia"] = "SK",
            ["Hungary"] = "HU",
            ["Romania"] = "RO",
            ["Bulgaria"] = "BG",
            ["Greece"] = "GR",
            ["Crete"] = "GR",
            ["Dodecanese"] = "GR",
            ["Turkey"] = "TR",
            ["Ukraine"] = "UA",
            ["Russia"] = "RU",
            ["Asiatic Russia"] = "RU",
            ["Belarus"] = "BY",
            ["Moldova"] = "MD",
            ["Lithuania"] = "LT",
            ["Latvia"] = "LV",
            ["Estonia"] = "EE",
            ["Finland"] = "FI",
            ["Aland"] = "AX",
            ["Sweden"] = "SE",
            ["Norway"] = "NO",
            ["Denmark"] = "DK",
            ["Faroe"] = "FO",
            ["Greenland"] = "GL",
            ["Iceland"] = "IS",
            ["Ireland"] = "IE",
            ["Australia"] = "AU",
            ["New Zealand"] = "NZ",
            ["Brazil"] = "BR",
            ["Argentina"] = "AR",
            ["Chile"] = "CL",
            ["Easter Is"] = "CL",
            ["Peru"] = "PE",
            ["Colombia"] = "CO",
            ["Venezuela"] = "VE",
            ["Ecuador"] = "EC",
            ["Galapagos"] = "EC",
            ["Bolivia"] = "BO",
            ["Paraguay"] = "PY",
            ["Uruguay"] = "UY",
            ["Suriname"] = "SR",
            ["Guyana"] = "GY",
            ["Fr Guiana"] = "GF",
            ["China"] = "CN",
            ["Taiwan"] = "TW",
            ["Hong Kong"] = "HK",
            ["Macao"] = "MO",
            ["S Korea"] = "KR",
            ["Philippines"] = "PH",
            ["Indonesia"] = "ID",
            ["Thailand"] = "TH",
            ["Vietnam"] = "VN",
            ["India"] = "IN",
            ["Pakistan"] = "PK",
            ["Bangladesh"] = "BD",
            ["Sri Lanka"] = "LK",
            ["Nepal"] = "NP",
            ["Mongolia"] = "MN",
            ["Kazakhstan"] = "KZ",
            ["Uzbekistan"] = "UZ",
            ["Kyrgyzstan"] = "KG",
            ["Tajikistan"] = "TJ",
            ["Turkmenistan"] = "TM",
            ["Azerbaijan"] = "AZ",
            ["Georgia"] = "GE",
            ["Armenia"] = "AM",
            ["Israel"] = "IL",
            ["Palestine"] = "PS",
            ["Jordan"] = "JO",
            ["Lebanon"] = "LB",
            ["Syria"] = "SY",
            ["Iraq"] = "IQ",
            ["Iran"] = "IR",
            ["Saudi Arabia"] = "SA",
            ["Yemen"] = "YE",
            ["Oman"] = "OM",
            ["UAE"] = "AE",
            ["Qatar"] = "QA",
            ["Bahrain"] = "BH",
            ["Kuwait"] = "KW",
            ["Egypt"] = "EG",
            ["Libya"] = "LY",
            ["Tunisia"] = "TN",
            ["Algeria"] = "DZ",
            ["Morocco"] = "MA",
            ["W Sahara"] = "EH",
            ["Sudan"] = "SD",
            ["S Sudan"] = "SS",
            ["Ethiopia"] = "ET",
            ["Eritrea"] = "ER",
            ["Kenya"] = "KE",
            ["Uganda"] = "UG",
            ["Tanzania"] = "TZ",
            ["Rwanda"] = "RW",
            ["Burundi"] = "BI",
            ["DR Congo"] = "CD",
            ["Congo"] = "CG",
            ["C Africa"] = "CF",
            ["Cameroon"] = "CM",
            ["Gabon"] = "GA",
            ["Eq Guinea"] = "GQ",
            ["Chad"] = "TD",
            ["Niger"] = "NE",
            ["Nigeria"] = "NG",
            ["Benin"] = "BJ",
            ["Togo"] = "TG",
            ["Ghana"] = "GH",
            ["Ivory Coast"] = "CI",
            ["Liberia"] = "LR",
            ["Sierra Leone"] = "SL",
            ["Guinea"] = "GN",
            ["Guinea-Bissau"] = "GW",
            ["Senegal"] = "SN",
            ["Gambia"] = "GM",
            ["Mauritania"] = "MR",
            ["Mali"] = "ML",
            ["Burkina Faso"] = "BF",
            ["South Africa"] = "ZA",
            ["Namibia"] = "NA",
            ["Botswana"] = "BW",
            ["Zimbabwe"] = "ZW",
            ["Zambia"] = "ZM",
            ["Malawi"] = "MW",
            ["Mozambique"] = "MZ",
            ["Angola"] = "AO",
            ["Lesotho"] = "LS",
            ["Eswatini"] = "SZ",
            ["Madagascar"] = "MG",
            ["Mauritius"] = "MU",
            ["Rodriguez"] = "MU",
            ["Seychelles"] = "SC",
            ["Comoros"] = "KM",
            ["Cape Verde"] = "CV",
            ["Sao Tome"] = "ST",
            ["Reunion"] = "RE",
            ["Mayotte"] = "YT",
            ["Cuba"] = "CU",
            ["Jamaica"] = "JM",
            ["Haiti"] = "HT",
            ["Dominican Rep"] = "DO",
            ["Bahamas"] = "BS",
            ["Barbados"] = "BB",
            ["Trinidad"] = "TT",
            ["Antigua"] = "AG",
            ["St Kitts"] = "KN",
            ["Dominica"] = "DM",
            ["St Lucia"] = "LC",
            ["St Vincent"] = "VC",
            ["Grenada"] = "GD",
            ["Belize"] = "BZ",
            ["Guatemala"] = "GT",
            ["Honduras"] = "HN",
            ["El Salvador"] = "SV",
            ["Nicaragua"] = "NI",
            ["Costa Rica"] = "CR",
            ["Panama"] = "PA",
            ["Cayman"] = "KY",
            ["Bermuda"] = "BM",
            ["Turks Caicos"] = "TC",
            ["Brit Virgin"] = "VG",
            ["Anguilla"] = "AI",
            ["Montserrat"] = "MS",
            ["Aruba"] = "AW",
            ["Curacao"] = "CW",
            ["Bonaire"] = "BQ",
            ["St Maarten"] = "SX",
            ["St Eustatius"] = "BQ",
            ["Saba"] = "BQ",
            ["Guadeloupe"] = "GP",
            ["Martinique"] = "MQ",
            ["St Martin"] = "MF",
            ["St Barthelemy"] = "BL",
            ["St Pierre"] = "PM",
            ["New Caledonia"] = "NC",
            ["Fr Polynesia"] = "PF",
            ["Wallis"] = "WF",
            ["Fiji"] = "FJ",
            ["Vanuatu"] = "VU",
            ["Solomon"] = "SB",
            ["Papua NG"] = "PG",
            ["Micronesia"] = "FM",
            ["Marshall Is"] = "MH",
            ["Palau"] = "PW",
            ["Tonga"] = "TO",
            ["Samoa"] = "WS",
            ["Niue"] = "NU",
            ["Tokelau"] = "TK",
            ["Tuvalu"] = "TV",
            ["Nauru"] = "NR",
            ["Kiribati"] = "KI",
            ["W Kiribati"] = "KI",
            ["C Kiribati"] = "KI",
            ["E Kiribati"] = "KI",
            ["Banaba"] = "KI",
            ["S Cook"] = "CK",
            ["Maldives"] = "MV",
            ["Singapore"] = "SG",
            ["Malaysia"] = "MY",
            ["W Malaysia"] = "MY",
            ["E Malaysia"] = "MY",
            ["Brunei"] = "BN",
            ["Cambodia"] = "KH",
            ["Laos"] = "LA",
            ["Myanmar"] = "MM",
            ["Afghanistan"] = "AF",
            ["Monaco"] = "MC",
            ["Andorra"] = "AD",
            ["San Marino"] = "SM",
            ["Vatican"] = "VA",
            ["Malta"] = "MT",
            ["Cyprus"] = "CY",
            ["Croatia"] = "HR",
            ["Slovenia"] = "SI",
            ["Bosnia"] = "BA",
            ["Serbia"] = "RS",
            ["Montenegro"] = "ME",
            ["N Macedonia"] = "MK",
            ["Albania"] = "AL",
            ["Kosovo"] = "XK",
            ["Gibraltar"] = "GI",
            ["Falklands"] = "FK",
            ["Antarctica"] = "AQ",
            ["Svalbard"] = "SJ",
            ["Jan Mayen"] = "SJ",
            ["Ascension"] = "SH",
            ["St Helena"] = "SH",
            ["Tristan"] = "SH",
            ["Bhutan"] = "BT",
            ["Djibouti"] = "DJ",
            ["Somalia"] = "SO",
            ["N Korea"] = "KP",
            ["Timor-Leste"] = "TL",
            ["Chagos"] = "IO",
            ["Pitcairn"] = "PN",
            ["Heard/Macquarie"] = "HM",
            ["Marion Is"] = "ZA",
            ["Market Reef"] = "FI",
            ["Corsica"] = "FR",
            ["Revillagigedo"] = "MX",
            ["San Andres"] = "CO",
            ["Cocos"] = "CR",
            ["Andaman"] = "IN",
            ["Lakshadweep"] = "IN",
            ["Sable Is"] = "CA",
            ["St Paul"] = "CA",
            ["UN"] = "UN",
            ["UN NY"] = "UN",
            ["ITU Geneva"] = "CH",
            ["UK Base Cyprus"] = "CY",
            ["French Ant"] = "TF",
            ["Agalega"] = "MU",
            ["St Brandon"] = "MU",
            ["Bouvet"] = "BV",
            ["Chatham"] = "NZ",
            ["Kermadec"] = "NZ",
            ["Auckland/Camp"] = "NZ",
        };
}
