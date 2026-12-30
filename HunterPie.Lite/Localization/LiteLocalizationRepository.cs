using HunterPie.Core.Client;
using HunterPie.Core.Client.Localization;
using HunterPie.Core.Client.Localization.Entity;
using HunterPie.Core.Game.Entity.Enemy;
using HunterPie.Core.Game.Enums;
using HunterPie.Core.Game.Services.Monster;
using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using System.Xml;

namespace HunterPie.Lite.Localization;

/// <summary>
/// Fast, cached localization repository supporting es-mx (Spanish LATAM) by default with
/// cascading fallback: selected language -> es-es (for Spanish locales) -> en-us.
/// </summary>
public sealed class LiteLocalizationRepository : ILocalizationRepository
{
    private readonly string _languagesDir;
    private readonly object _reloadLock = new();
    private XmlDocument _document;
    private readonly ConcurrentDictionary<string, LocalizationData> _cache = new(StringComparer.Ordinal);
    private readonly MonsterVariantNameService _monsterVariantNameService;
    private string _currentLanguage;

    public string CurrentLanguage => _currentLanguage;

    public bool IsSpanish => _currentLanguage.StartsWith("es-", StringComparison.OrdinalIgnoreCase);

    public LiteLocalizationRepository(string languageFileName, string? languagesDir = null)
    {
        _languagesDir = languagesDir ?? ClientInfo.LanguagesPath;
        _currentLanguage = NormalizeLanguageFileName(languageFileName);
        _document = LoadMergedDocument(_currentLanguage, _languagesDir);
        _monsterVariantNameService = new MonsterVariantNameService(
            localizationRepository: this,
            monsterNamesRepository: WithScope("//Strings/Monsters/Wilds/Monster")
        );
    }

    public string LocalizeMonsterName(int monsterId, VariantType variant)
    {
        string raw = _monsterVariantNameService.GetName(monsterId, variant).Trim();
        while (raw.Contains("  ", StringComparison.Ordinal))
            raw = raw.Replace("  ", " ", StringComparison.Ordinal);
        return raw;
    }

    public void Reload(string languageFileName)
    {
        string normalized = NormalizeLanguageFileName(languageFileName);
        lock (_reloadLock)
        {
            _document = LoadMergedDocument(normalized, _languagesDir);
            _currentLanguage = normalized;
            _cache.Clear();
        }
    }

    public string[] GetAvailableLanguages()
    {
        if (!Directory.Exists(_languagesDir))
            return ["es-mx.xml", "en-us.xml"];

        return Directory.GetFiles(_languagesDir, "*.xml")
            .Select(Path.GetFileName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray()!;
    }

    public LocalizationData FindBy(string path)
    {
        return _cache.GetOrAdd(path, static (p, repo) => repo.ResolveUncached(p), this);
    }

    public bool ExistsBy(string path)
    {
        lock (_reloadLock)
        {
            XmlAttributeCollection? attributes = _document.SelectSingleNode(path)?.Attributes;
            return attributes?["String"]?.Value is not null;
        }
    }

    public string FindStringBy(string path) => FindBy(path).String;

    public LocalizationData FindByEnum<T>(T value) where T : notnull
    {
        string stringValue = value.ToString() ?? string.Empty;
        MemberInfo? memberInfo = value.GetType().GetMember(stringValue).FirstOrDefault();
        LocalizationAttribute? attribute = memberInfo?.GetCustomAttribute<LocalizationAttribute>();

        return attribute is not null
            ? FindBy(attribute.XPath)
            : CreateDefault(stringValue);
    }

    public IScopedLocalizationRepository WithScope(string scope) =>
        new ScopedLocalizationRepository(scope, this);

    public string LocalizePart(string partId)
    {
        if (string.IsNullOrWhiteSpace(partId))
            return "?";

        string xpath = $"//Strings/Monsters/Shared/Part[@Id='{partId}']";
        LocalizationData data = FindBy(xpath);
        string raw = data.String != xpath ? data.String : partId.Replace("PART_", string.Empty).Replace('_', ' ');
        return CompactPartName(raw, IsSpanish);
    }

    private static string CompactPartName(string name, bool isSpanish)
    {
        if (name.Length <= 15)
            return name;

        if (isSpanish)
        {
            return name
                .Replace(" delantera izquierda", " del. Izq.", StringComparison.OrdinalIgnoreCase)
                .Replace(" delantera derecha", " del. Der.", StringComparison.OrdinalIgnoreCase)
                .Replace(" trasera izquierda", " tras. Izq.", StringComparison.OrdinalIgnoreCase)
                .Replace(" trasera derecha", " tras. Der.", StringComparison.OrdinalIgnoreCase)
                .Replace(" izquierda", " Izq.", StringComparison.OrdinalIgnoreCase)
                .Replace(" derecha", " Der.", StringComparison.OrdinalIgnoreCase)
                .Replace(" izquierdo", " Izq.", StringComparison.OrdinalIgnoreCase)
                .Replace(" derecho", " Der.", StringComparison.OrdinalIgnoreCase)
                .Replace(" izquierdas", " Izq.", StringComparison.OrdinalIgnoreCase)
                .Replace(" derechas", " Der.", StringComparison.OrdinalIgnoreCase);
        }

        return name
            .Replace("Left ", "L. ", StringComparison.Ordinal)
            .Replace("Right ", "R. ", StringComparison.Ordinal);
    }

    public string LocalizeAilment(string ailmentId)
    {
        if (string.IsNullOrWhiteSpace(ailmentId))
            return "?";

        // Explicit clean names for Wilds mechanics not translated in es-mx.xml (avoid raw English fallback)
        string? wildsOverride = ailmentId switch
        {
            "AILMENT_ENRAGE" => IsSpanish ? "Furia" : "Enrage",
            "AILMENT_OFFSET" => IsSpanish ? "Parry" : "Parry (Offset)",
            "AILMENT_POWERCLASH" => IsSpanish ? "Choque" : "Power Clash",
            "AILMENT_SHOCKTRAP" => IsSpanish ? "T. Eléctrica" : "Shock Trap",
            "AILMENT_PITFALLTRAP" => IsSpanish ? "T. Escollo" : "Pitfall Trap",
            "AILMENT_VINETRAP" => IsSpanish ? "T. Enredad." : "Vine Trap",
            "AILMENT_FELYNETRAP" => IsSpanish ? "T. Felyne" : "Felyne Trap",
            "AILMENT_FLAYER_PL1" => IsSpanish ? "Desollador J1" : "Flayer P1",
            "AILMENT_FLAYER_PL2" => IsSpanish ? "Desollador J2" : "Flayer P2",
            "AILMENT_FLAYER_PL3" => IsSpanish ? "Desollador J3" : "Flayer P3",
            "AILMENT_FLAYER_PL4" => IsSpanish ? "Desollador J4" : "Flayer P4",
            "AILMENT_CONVERT_ELEMENT" => IsSpanish ? "Conv. Elem." : "Convert Elem.",
            _ => null
        };
        if (wildsOverride is not null)
            return wildsOverride;

        string xpath = $"//Strings/Ailments/Rise/Ailment[@Id='{ailmentId}']";
        LocalizationData data = FindBy(xpath);
        if (data.String != xpath)
            return data.String;

        return ailmentId.Replace("AILMENT_", string.Empty).Replace('_', ' ');
    }

    public string LocalizeWeapon(Weapon weapon) => weapon switch
    {
        Weapon.Greatsword => IsSpanish ? "Gran Espada" : "GS",
        Weapon.SwordAndShield => IsSpanish ? "Espada y Escudo" : "SnS",
        Weapon.DualBlades => IsSpanish ? "Espadas Dobles" : "DB",
        Weapon.Longsword => IsSpanish ? "Espada Larga" : "LS",
        Weapon.Hammer => IsSpanish ? "Martillo" : "Hammer",
        Weapon.HuntingHorn => IsSpanish ? "Cornamusa" : "HH",
        Weapon.Lance => IsSpanish ? "Lanza" : "Lance",
        Weapon.GunLance => IsSpanish ? "Lanza Pistola" : "GL",
        Weapon.SwitchAxe => IsSpanish ? "Hacha Espada" : "SwAxe",
        Weapon.ChargeBlade => IsSpanish ? "Hacha Cargada" : "CB",
        Weapon.InsectGlaive => IsSpanish ? "Glaive Insecto" : "IG",
        Weapon.Bow => IsSpanish ? "Arco" : "Bow",
        Weapon.HeavyBowgun => IsSpanish ? "Ballesta Pesada" : "HBG",
        Weapon.LightBowgun => IsSpanish ? "Ballesta Ligera" : "LBG",
        _ => IsSpanish ? "Arma" : "Weapon"
    };

    public string UiText(string key) => IsSpanish ? GetSpanishUiText(key) : GetEnglishUiText(key);

    private static string GetSpanishUiText(string key) => key switch
    {
        "WIDGET_MONSTERS" => "Monstruos",
        "WIDGET_DAMAGE" => "Medidor de Daño",
        "DESIGN_MODE_BANNER" => "MODO DISEÑO — Arrastra | Bordes: estirar | Rueda o +/-: tamaño | Ctrl: opacidad | Esc: salir",
        "DESIGN_MODE_CONFIG_BTN" => "⚙ Config",
        "DESIGN_MODE_EXIT_BTN" => "Guardar y salir (Esc)",
        "SETTINGS_TITLE" => "Configuración",
        "TAB_MONSTERS" => "Monstruos",
        "TAB_DAMAGE" => "Daño / DPS",
        "TAB_SYNC" => "Sala / Sync",
        "TAB_GENERAL" => "General",
        "SUBTAB_MON_CARD" => "Tarjeta",
        "SUBTAB_MON_AILMENTS" => "Estados",
        "SUBTAB_MON_PARTS" => "Partes",
        "SETTINGS_SEC_WIDGETS" => "Widgets",
        "SETTINGS_SEC_ELEMENTS" => "Elementos visibles",
        "SETTINGS_SEC_WINDOW" => "Monitor y Visibilidad",
        "SETTINGS_SEC_APPEARANCE" => "Ancho, Tamaño y Opacidad",
        "SETTINGS_WIDTH_COL" => "Ancho",
        "SETTINGS_SCALE_COL" => "Tamaño",
        "SETTINGS_OPACITY_COL" => "Opacidad",
        "SETTINGS_PILL_COLUMNS" => "Columnas de píldoras (Estados y Partes)",
        "SETTINGS_COL_2" => "2 col",
        "SETTINGS_COL_3" => "3 col",
        "SETTINGS_COL_4" => "4 col",
        "SETTINGS_MONITOR_LABEL" => "Pantalla",
        "MONITOR_GAME_AUTO" => "Juego (Auto)",
        "MONITOR_ALL" => "Todas las pantallas",
        "MONITOR_SHORT" => "Pantalla",
        "MONITOR_PRIMARY_SHORT" => "Princ.",
        "SETTINGS_MONSTER_SHORT" => "Monstruos",
        "SETTINGS_DAMAGE_SHORT" => "Daño / DPS",
        "SETTINGS_SHOW_MONSTER_ICON" => "Icono del monstruo",
        "SETTINGS_SHOW_WEAKNESSES" => "Debilidades elementales (iconos)",
        "SETTINGS_SHOW_PARTS" => "Partes rompibles y cercenables",
        "SETTINGS_SHOW_AILMENTS" => "Estados alterados y acumulables",
        "SETTINGS_SHOW_CROWN" => "Corona (Oro / Plata / Mini)",
        "SETTINGS_SHOW_ENRAGE" => "Indicador de furia",
        "SETTINGS_SHOW_CAPTURE_BADGE" => "Estado CAPTURABLE (etiqueta)",
        "SETTINGS_SHOW_CAPTURE" => "Línea de captura en la barra de vida",
        "SETTINGS_SHOW_DECIMALS" => "Mostrar valores con decimales (.0)",
        "SETTINGS_AIL_WHEN" => "Cuándo aparecen las píldoras",
        "AIL_VIS_STICKY" => "Fijas al tocar",
        "AIL_VIS_ACTIVE" => "Al aplicar",
        "AIL_VIS_PROC" => "Solo al entrar",
        "AIL_VIS_ALWAYS" => "Siempre",
        "SETTINGS_AIL_AUTOHIDE" => "Auto-ocultar inactivos (20 s sin cambios)",
        "SETTINGS_PART_AUTOHIDE" => "Auto-ocultar partes sin golpear (20 s)",
        "SETTINGS_AIL_HOW" => "Cómo mostrar valores",
        "AIL_STYLE_SMART" => "Inteligente",
        "AIL_STYLE_PCT" => "Todo en %",
        "AIL_STYLE_VAL" => "Valor (x/y)",
        "AIL_STYLE_BAR" => "Barra + %",
        "SETTINGS_AIL_PULSE" => "Pulso dorado al estar por activarse",
        "SETTINGS_AIL_ICONS" => "Iconos de estados alterados",
        "SETTINGS_AIL_SELECT" => "Estados visibles (clic para activar/ocultar)",
        "SETTINGS_AIL_TRAPS" => "Trampas",
        "SETTINGS_AIL_FLAYER" => "Desollador",
        "SETTINGS_SHOW_WEAPON_ICON" => "Icono del arma",
        "SETTINGS_SHOW_WEAPON_NAME" => "Nombre del arma",
        "SETTINGS_SHOW_HR" => "Mostrar nivel de cazador (RC)",
        "RANK_SHORT" => "RC",
        "TIP_SHOW_HR_T" => "Nivel de cazador (RC)",
        "TIP_SHOW_HR_B" => "Muestra el Rango de Cazador (RC) de cada jugador junto a su porcentaje en el medidor de daño (se sincroniza también desde el Host).",
        "SETTINGS_SHOW_AFFINITY" => "Mostrar afinidad (%)",
        "AFFINITY_SHORT" => "AF",
        "TIP_SHOW_AFFINITY_T" => "Afinidad de jugadores (%)",
        "TIP_SHOW_AFFINITY_B" => "Muestra la afinidad actual (%) de cada cazador en el medidor de daño (se actualiza con habilidades activas y se sincroniza desde el Host).",
        "SETTINGS_SHOW_DPS" => "Mostrar DPS/s",
        "SETTINGS_SHOW_PCT" => "Mostrar porcentaje (%)",
        "SETTINGS_SHOW_NPCS" => "Mostrar NPCs / acompañantes",
        "SETTINGS_ONLY_COMBAT" => "Mostrar solo durante combate",
        "SETTINGS_PLATFORM_SEC" => "Plataforma del jugador",
        "PLATFORM_MODE_HIDDEN" => "Ocultar",
        "PLATFORM_MODE_ICON" => "Ícono",
        "PLATFORM_MODE_LABEL" => "Etiqueta",
        "PLATFORM_MODE_BOTH" => "Ambos",
        "TIP_PLT_HIDDEN_T" => "Ocultar plataforma",
        "TIP_PLT_HIDDEN_B" => "No muestra indicador de plataforma junto al nombre de cada cazador (estilo minimalista).",
        "TIP_PLT_ICON_T" => "Ícono de plataforma",
        "TIP_PLT_ICON_B" => "Muestra un ícono vectorial compacto de Steam, PlayStation o Xbox junto al nombre del cazador (sincronizado también desde el Host).",
        "TIP_PLT_LABEL_T" => "Etiqueta de plataforma",
        "TIP_PLT_LABEL_B" => "Muestra una etiqueta compacta (PC, PS5 o XBOX) junto al nombre del cazador (sincronizado también desde el Host).",
        "TIP_PLT_BOTH_T" => "Ícono y etiqueta",
        "TIP_PLT_BOTH_B" => "Muestra el ícono vectorial junto con la etiqueta (PC, PS5 o XBOX) dentro de una píldora compacta.",
        "SETTINGS_SEC_BEHAVIOR" => "Comportamiento",
        "SETTINGS_SEC_PERF" => "Rendimiento e Idioma",
        "SETTINGS_MONSTER_WIDGET" => "Monstruos (Vida / Partes / Estados)",
        "SETTINGS_DAMAGE_WIDGET" => "Medidor de Daño / DPS",
        "SETTINGS_POLLING_SHORT" => "Escaneo",
        "SETTINGS_FPS_SHORT" => "FPS máx. overlay",
        "SETTINGS_RESET_BTN" => "Restablecer pos.",
        "SETTINGS_CONFIG_BTN" => "Abrir JSON",
        "SETTINGS_LOG_BTN" => "Abrir log",
        "SETTINGS_SEC_HOTKEYS" => "Atajos de teclado",
        "SETTINGS_HK_DESIGN" => "Modo Diseño",
        "SETTINGS_HK_PRESETS" => "Rápidos",
        "SETTINGS_HK_DESIGN_ALT" => "Alternativa",
        "SETTINGS_HK_TOGGLE" => "Ocultar overlay",
        "SETTINGS_HK_PRESS" => "Pulsa una tecla... (Esc)",
        "SETTINGS_HK_NONE" => "Desactivada",
        "SETTINGS_HK_INVALID" => "Usa F1-F12, Insert, Pause, ScrLk o Ctrl/Alt + tecla",
        "SETTINGS_HK_CONFLICT" => "Esa tecla ya está asignada a otra acción",
        "SETTINGS_HK_IN_USE" => "Tecla ocupada por otro programa en Windows",
        "TARGET_SHORT_MARKED" => "Marcado",
        "TARGET_SHORT_LOCKON" => "Lock-on",
        "TARGET_SHORT_AUTO" => "Auto",
        "TARGET_SHORT_ALL" => "Todos",
        "DPS_SHORT_FIRST_HIT" => "1er golpe → Fin",
        "DPS_SHORT_ACTIVE" => "Solo pegando",
        "SETTINGS_OW_RESET_SEC" => "Reseteo en Mundo Abierto (Expedición)",
        "OW_RESET_NEXT" => "Al golpear otro",
        "OW_RESET_KILL" => "Al morir",
        "OW_RESET_MAP" => "Manual / Mapa",
        "SETTINGS_RESET_DMG_BTN" => "↻ Reiniciar contador de daño",
        "WAITING_GAME" => "Esperando Monster Hunter Wilds...",
        "DEMO_MODE_TAG" => "DEMO",
        "TOTAL_DAMAGE" => "Daño total",
        "CAPTURABLE" => "CAPTURABLE",
        "ENRAGED" => "FURIA",
        "CROWN_GOLD" => "Corona Oro",
        "CROWN_SILVER" => "Corona Plata",
        "CROWN_MINI" => "Corona Mini",
        "PARTS_HEADER" => "Partes",
        "SEVERABLE_HEADER" => "Cercenable",
        "BREAKABLE_HEADER" => "Partes por romper (≤33%)",
        "BREAKABLE_HEADER_HALF" => "Partes por romper (≤50%)",
        "BREAKABLE_HEADER_DAMAGED" => "Partes dañadas",
        "BREAKABLE_HEADER_ALL" => "Partes rompibles",
        "PART_BROKEN_BADGE" => "✓ ROTA",
        "PART_BROKEN_SHORT" => "✓ ROTA",
        "PART_SEVERED_BADGE" => "✓ CORTADA",
        "PART_SEVERED_SHORT" => "✓ CORT.",
        "SETTINGS_SEC_BREAKABLE" => "Partes rompibles",
        "SETTINGS_SEC_SEVERABLE" => "Partes cercenables (Cola, etc.)",
        "SETTINGS_SHOW_BREAKABLE" => "Mostrar partes rompibles",
        "SETTINGS_SHOW_SEVERABLE" => "Mostrar partes cercenables",
        "SETTINGS_HIDE_BROKEN" => "Ocultar partes ya rotas / cortadas",
        "SETTINGS_PART_WHEN" => "Cuándo aparecen",
        "SETTINGS_PART_HOW" => "Cómo se muestran",
        "PART_BRK_VIS_33" => "≤33%",
        "PART_BRK_VIS_50" => "≤50%",
        "PART_BRK_VIS_DMG" => "Al golpear",
        "PART_BRK_VIS_ALL" => "Siempre",
        "PART_BRK_STY_PCT" => "Píldora %",
        "PART_BRK_STY_BAR" => "Barra + %",
        "PART_BRK_STY_VAL" => "Valor (x/y)",
        "PART_BRK_STY_FULL" => "Barra llena",
        "PART_SEV_VIS_ALL" => "Siempre",
        "PART_SEV_VIS_DMG" => "Al golpear",
        "PART_SEV_VIS_50" => "≤50%",
        "PART_SEV_VIS_33" => "≤33%",
        "PART_SEV_STY_HP" => "Barra + HP",
        "PART_SEV_STY_PCT" => "Barra + %",
        "PART_SEV_STY_PILL" => "Píldora %",
        "AILMENTS_HEADER" => "Estados y acumulables",
        "HIT_LEFT_ONE" => "Falta 1",
        "HITS_LEFT_FMT" => "Faltan {0}",
        "BREAKS" => "Rot.",
        "TRAY_DESIGN_MODE" => "Modo Diseño y Configuración (ScrollLock)",
        "TRAY_DESIGN_MODE_BASE" => "Modo Diseño y Configuración",
        "TRAY_SHOW_OVERLAY" => "Mostrar Overlay (F9)",
        "TRAY_SHOW_OVERLAY_BASE" => "Mostrar Overlay",
        "TRAY_SHOW_MONSTERS" => "Widget: Monstruos (Vida/Partes/Estados)",
        "TRAY_SHOW_DAMAGE" => "Widget: Daño / DPS",
        "TRAY_SHOW_ZERO_AILMENTS" => "Mostrar estados en 0%",
        "TRAY_SHOW_FLAYER_AILMENT" => "Mostrar estado Desollador (Flayer)",
        "TRAY_HIDE_UNFOCUSED" => "Ocultar si el juego pierde foco",
        "TRAY_HIDE_GAME_UI" => "Ocultar al abrir menús del juego",
        "TRAY_TARGET_FILTER" => "Filtro de monstruos",
        "TARGET_MARKED_QUEST" => "Solo marcado / objetivo de misión (Recomendado)",
        "TARGET_LOCKON_ONLY" => "Estrictamente marcado (solo Lock-on)",
        "TARGET_AUTO_INFER" => "Automático (HunterPie Infer)",
        "TARGET_ALL" => "Todos los de la zona",
        "TRAY_DPS_MODE" => "Cálculo de DPS",
        "DPS_FIRST_HIT_TO_DEATH" => "1er golpe hasta muerte/captura (Estándar)",
        "DPS_ACTIVE_COMBAT" => "Solo tiempo pegando (pausa en campamento/muerte)",
        "TRAY_DEMO_MODE" => "Modo Demo (vista previa sin juego)",
        "TRAY_LANGUAGE" => "Idioma",
        "TRAY_POLLING" => "Frecuencia de escaneo",
        "TRAY_MAX_FPS" => "FPS máx. del overlay",
        "TRAY_RESET_LAYOUT" => "Restablecer posiciones",
        "TRAY_OPEN_CONFIG" => "Abrir lite-config.json",
        "TRAY_OPEN_LOG" => "Abrir registro (log)",
        "TRAY_EXIT" => "Salir de HunterPie.Lite",
        "STATUS_ATTACHED" => "Conectado a Monster Hunter Wilds (Solo lectura)",
        "STATUS_WAITING" => "Esperando Monster Hunter Wilds...",
        "STATUS_ADMIN_NEEDED" => "Permiso denegado al leer el juego — ejecuta como Administrador si es necesario",
        "STATUS_UNSUPPORTED_PATCH" => "Parche de MH Wilds no mapeado aún — agrega el archivo .map en Address/",
        // --- Tooltips (ES-MX) ---
        "TIP_M_ENABLED_T" => "Widget de Monstruos",
        "TIP_M_ENABLED_B" => "Muestra u oculta las tarjetas de vida, debilidades, estados alterados y partes de los monstruos.",
        "TIP_D_ENABLED_T" => "Widget de Daño / DPS",
        "TIP_D_ENABLED_B" => "Muestra u oculta el medidor de daño total, porcentaje y DPS del grupo.",
        "TIP_WIDTH_T" => "Ancho horizontal del widget",
        "TIP_WIDTH_B" => "Estira o encoge la tarjeta en horizontal sin cambiar el tamaño de letra. También puedes arrastrar los bordes izquierdo o derecho del widget directamente.",
        "TIP_SCALE_T" => "Escala / Tamaño general",
        "TIP_SCALE_B" => "Agranda o reduce proporcionalmente todo el widget (alternativa a la rueda del ratón o teclas +/-).",
        "TIP_OPACITY_T" => "Transparencia (Opacidad)",
        "TIP_OPACITY_B" => "Controla qué tan opaco o translúcido se ve el widget (alternativa a Ctrl + rueda o Ctrl + +/-).",
        "TIP_FILTER_MARKED_T" => "Filtro: Marcado (Recomendado)",
        "TIP_FILTER_MARKED_B" => "Muestra el monstruo que tienes marcado; si no marcas ninguno, muestra el objetivo de la misión o el que estás golpeando.",
        "TIP_FILTER_LOCKON_T" => "Filtro: Solo Lock-on",
        "TIP_FILTER_LOCKON_B" => "Modo estricto: únicamente muestra el monstruo que tengas fijado actualmente con el marcador del juego.",
        "TIP_FILTER_AUTO_T" => "Filtro: Automático (Infer)",
        "TIP_FILTER_AUTO_B" => "Inferencia de HunterPie: muestra el monstruo marcado o el más cercano / dañado dentro de 80 m.",
        "TIP_FILTER_ALL_T" => "Filtro: Todos en la zona",
        "TIP_FILTER_ALL_B" => "Muestra hasta 3 monstruos grandes vivos presentes en el mapa al mismo tiempo.",
        "TIP_WEAK_T" => "Debilidades elementales",
        "TIP_WEAK_B" => "Muestra los iconos de los elementos débiles del monstruo (Fuego, Agua, Hielo, Rayo, Dragón) arriba de la barra de vida.",
        "TIP_PARTS_T" => "Partes rompibles y cercenables",
        "TIP_PARTS_B" => "Muestra partes cercenables (como la Cola) con barra de vida y partes rompibles (≤33% vida) como píldoras fijas hasta romperse.",
        "TIP_AILS_T" => "Estados y acumulables",
        "TIP_AILS_B" => "Muestra el bloque de estados alterados y mecánicas (Parry, Choque, Montar, Flash, Parálisis, etc.) debajo de la barra de vida.",
        "TIP_CROWN_T" => "Coronas de tamaño",
        "TIP_CROWN_B" => "Muestra el ícono y color de corona (Oro ★, Plata ☆ o Mini ▾) junto al nombre del monstruo.",
        "TIP_ENRAGE_T" => "Indicador de Furia",
        "TIP_ENRAGE_B" => "Resalta el borde en naranja y muestra el temporizador mientras el monstruo está enfurecido.",
        "TIP_CAP_BADGE_T" => "Estado CAPTURABLE",
        "TIP_CAP_BADGE_B" => "Muestra la etiqueta cian CAPTURABLE junto al nombre cuando el monstruo ya puede capturarse.",
        "TIP_CAP_T" => "Línea de captura en la barra",
        "TIP_CAP_B" => "Dibuja la barrita vertical cian sobre la barra de vida indicando el punto exacto de captura. Desactívala para dejar la barra limpia y conservar solo la etiqueta CAPTURABLE.",
        "TIP_MONSTER_ICON_T" => "Icono del monstruo",
        "TIP_MONSTER_ICON_B" => "Muestra el icono oficial de MH Wilds del monstruo en la esquina superior izquierda de su tarjeta.",
        "TIP_DECIMALS_T" => "Mostrar valores con decimales (.0)",
        "TIP_DECIMALS_B" => "ON: muestra vida, porcentajes y DPS con 1 decimal (ej. 18,525.0 • 65.0% • 131.6/s). OFF: redondea a números enteros limpios (18,525 • 65% • 132/s).",
        "TIP_AVIS_STICKY_T" => "Cuándo: Fijas al tocar",
        "TIP_AVIS_STICKY_B" => "Ocultas en 0%. Cada píldora aparece al primer golpe/acumulación y conserva su posición fija toda la cacería.",
        "TIP_AVIS_ACTIVE_T" => "Cuándo: Al aplicar (>0%)",
        "TIP_AVIS_ACTIVE_B" => "Solo visibles mientras el estado está acumulándose (>0%) o activo. Si vuelve a 0% se oculta de nuevo (incluso si ya se activó antes).",
        "TIP_AVIS_PROC_T" => "Cuándo: Solo al entrar el efecto",
        "TIP_AVIS_PROC_B" => "No muestra barras parciales previas: la píldora solo aparece cuando el estado/efecto realmente se activa (parálisis, sueño, flash, parry/choque recién aplicado, etc.).",
        "TIP_AVIS_ALWAYS_T" => "Cuándo: Siempre visibles",
        "TIP_AVIS_ALWAYS_B" => "Muestra desde el principio todos los estados que tengas activados abajo, incluso si están en 0%.",
        "TIP_AIL_AUTOHIDE_T" => "Auto-ocultar estados inactivos",
        "TIP_AIL_AUTOHIDE_B" => "Oculta automáticamente las píldoras cuya acumulación lleve 20 segundos sin cambiar (y que no estén activas). Vuelven a aparecer en cuanto les vuelvas a pegar.",
        "TIP_PART_AUTOHIDE_T" => "Auto-ocultar partes inactivas",
        "TIP_PART_AUTOHIDE_B" => "Oculta automáticamente las partes que no hayan recibido daño en los últimos 20 segundos para mantener el overlay limpio.",
        "TIP_PART_BRK_50_T" => "Rompibles: ≤50% de vida",
        "TIP_PART_BRK_50_B" => "Aparece cuando a la parte le queda la mitad o menos de vida para romperse.",
        "TIP_PART_SEV_33_T" => "Cercenables: ≤33% de vida",
        "TIP_PART_SEV_33_B" => "Solo aparece cuando la cola (u otra parte cortable) está a un tercio o menos de cortarse.",
        "TIP_ASTY_SMART_T" => "Formato: Inteligente",
        "TIP_ASTY_SMART_B" => "Muestra golpes estimados en Parry y ~Choque solo en solitario; en grupo (y siempre en Montar) muestra el % real para no engañar.",
        "TIP_ASTY_PCT_T" => "Formato: Todo en %",
        "TIP_ASTY_PCT_B" => "Muestra todos los estados acumulables únicamente como porcentaje de 0% a 100%.",
        "TIP_ASTY_VAL_T" => "Formato: Valor (x/y)",
        "TIP_ASTY_VAL_B" => "Muestra los valores numéricos exactos de acumulación actual y umbral máximo (ej. 200/301).",
        "TIP_ASTY_BAR_T" => "Formato: Barra + %",
        "TIP_ASTY_BAR_B" => "Añade una mini barra de progreso translúcida dentro de cada píldora junto con el texto inteligente.",
        "TIP_PILL_COLS_T" => "Columnas de píldoras (2 / 3 / 4)",
        "TIP_PILL_COLS_B" => "Define cuántas píldoras se muestran por fila en Estados y Partes rompibles. Al cambiar a 3 o 4 columnas se ajusta el ancho automáticamente; puedes estirarlo a tu gusto.",
        "TIP_PULSE_T" => "Pulso dorado de aviso",
        "TIP_PULSE_B" => "Anima un brillo dorado en la píldora cuando falta 1 golpe o ≥80% de acumulación para activar el efecto.",
        "TIP_AIL_ICONS_T" => "Iconos de estados",
        "TIP_AIL_ICONS_B" => "Muestra el icono vectorial de cada estado alterado o mecánica a la izquierda dentro de su píldora.",
        "TIP_AIL_TOGGLE_T" => "Mostrar u ocultar estado",
        "TIP_AIL_TOGGLE_B" => "Haz clic para activar (ON) u ocultar (OFF) este estado individualmente en la tarjeta del monstruo.",
        "TIP_DPS_FIRST_HIT_T" => "DPS: 1er golpe → Fin (Estándar)",
        "TIP_DPS_FIRST_HIT_B" => "El reloj arranca con el primer golpe al monstruo y se congela al matarlo o capturarlo. Incluye tiempos curando, persiguiendo o regresando del campamento: mide tu DPS real total de la cacería.",
        "TIP_DPS_ACTIVE_T" => "DPS: Solo pegando (Tiempo activo)",
        "TIP_DPS_ACTIVE_B" => "Solo cuenta los segundos en los que haces daño activo. Si dejas de golpear por más de 10 s (campamento, carrito o cambio de zona), el reloj se pausa hasta tu siguiente golpe.",
        "TIP_OW_NEXT_T" => "Mundo abierto: Al golpear otro monstruo",
        "TIP_OW_NEXT_B" => "Recomendado. Al matar/capturar un monstruo en mundo abierto conserva el resumen final mientras descuartizas, y resetea a 0 automáticamente al golpear al siguiente monstruo. En misiones de varios objetivos siempre suma la misión completa.",
        "TIP_OW_KILL_T" => "Mundo abierto: Al morir (inmediato)",
        "TIP_OW_KILL_B" => "Reinicia daño y reloj a 0 en el instante en que muere o se captura un monstruo en mundo abierto. En misiones de varios objetivos siempre suma todos los objetivos de la misión.",
        "TIP_OW_MAP_T" => "Mundo abierto: Manual / Por mapa",
        "TIP_OW_MAP_B" => "Acumula el daño de todos los monstruos que caces en la misma expedición sin resetearse hasta cambiar de mapa, iniciar misión o pulsar «Reiniciar contador de daño».",
        "TIP_RESET_DMG_T" => "Reiniciar contador de daño",
        "TIP_RESET_DMG_B" => "Pone el daño y el reloj de DPS a 0 al instante para iniciar una medición nueva (útil en mundo abierto o zona de entrenamiento).",
        "TIP_WICON_T" => "Icono del arma",
        "TIP_WICON_B" => "Muestra el icono oficial del arma de cada cazador a la izquierda de su fila.",
        "TIP_WNAME_T" => "Nombre del arma",
        "TIP_WNAME_B" => "Muestra el nombre del arma entre corchetes junto al nombre del jugador.",
        "TIP_SHOW_DPS_T" => "Mostrar DPS por segundo",
        "TIP_SHOW_DPS_B" => "Muestra el daño por segundo (DPS/s) de cada miembro debajo de su barra de nombre.",
        "TIP_SHOW_PCT_T" => "Mostrar porcentaje (%)",
        "TIP_SHOW_PCT_B" => "Muestra qué porcentaje del daño total del equipo aportó cada cazador.",
        "TIP_NPCS_T" => "Mostrar NPCs / acompañantes",
        "TIP_NPCS_B" => "Incluye o excluye a los cazadores de apoyo NPC y acompañantes en el medidor de daño.",
        "TIP_ONLY_COMBAT_T" => "Solo durante combate",
        "TIP_ONLY_COMBAT_B" => "Oculta el medidor de daño hasta que alguien haga al menos 1 punto de daño.",
        "TIP_MONITOR_T" => "Pantalla / Soporte multimonitor",
        "TIP_MONITOR_B" => "Elige dónde aparece el overlay: «Juego (Auto)» sigue a MH Wilds; elegir tu 2da pantalla muestra toda la info ahí con 0 impacto en G-Sync/FPS del monitor principal; «Todas» abarca todas las pantallas para repartir widgets entre monitores.",
        "TIP_UNFOCUSED_T" => "Ocultar sin foco del juego",
        "TIP_UNFOCUSED_B" => "Oculta el overlay cuando haces Alt+Tab a otra ventana. Si pones el overlay en tu 2da pantalla y quieres verlo siempre, desactívalo.",
        "TIP_GAMEUI_T" => "Ocultar al abrir menús",
        "TIP_GAMEUI_B" => "Oculta temporalmente los widgets cuando abres el mapa, inventario o diálogos dentro de MH Wilds.",
        "TIP_DEMO_T" => "Modo Demo (vista previa)",
        "TIP_DEMO_B" => "Simula una cacería con datos en vivo para probar y acomodar tus widgets sin tener abierto MH Wilds.",
        "TIP_POLL_T" => "Frecuencia de escaneo",
        "TIP_POLL_B" => "Cada cuántos milisegundos se lee la memoria del juego (solo lectura). 100 ms ofrece gran fluidez con mínimo uso de CPU.",
        "TIP_FPS_T" => "FPS máximos del overlay",
        "TIP_FPS_B" => "Límite de redibujado cuando cambian datos (0 FPS si no hay cambios). 20–30 FPS es ideal para casi 0% GPU.",
        "TIP_LANG_T" => "Idioma de la aplicación",
        "TIP_LANG_B" => "Cambia al instante el idioma de la interfaz, monstruos, partes, armas y estados.",
        "TIP_RESET_T" => "Restablecer diseño",
        "TIP_RESET_B" => "Devuelve la posición, ancho, tamaño y opacidad de todos los widgets a sus valores por defecto.",
        "TIP_CFG_T" => "Abrir configuración JSON",
        "TIP_CFG_B" => "Abre lite-config.json para revisar o respaldar manualmente todas tus preferencias.",
        "TIP_LOG_T" => "Abrir registro (log)",
        "TIP_LOG_B" => "Abre HunterPie.Lite.log para ver el estado de conexión con el juego y mensajes de diagnóstico.",
        "TIP_PANEL_SCALE_T" => "Tamaño del panel de Configuración",
        "TIP_PANEL_SCALE_B" => "Agranda o reduce este panel de configuración (75%–220%). También puedes usar la rueda del ratón sobre el panel o las teclas +/-.",
        "TIP_VERSION_EGG_T" => "HunterPie.Lite",
        "TIP_VERSION_EGG_B" => "¿Escuchas un aleteo con lentes y $20 a lo lejos...? (clic x3)",
        "TIP_PART_SHOW_BRK_T" => "Mostrar partes rompibles",
        "TIP_PART_SHOW_BRK_B" => "Activa o desactiva el seguimiento de partes rompibles (Cabeza, Patas, Alas, Cuernos, etc.).",
        "TIP_PART_SHOW_SEV_T" => "Mostrar partes cercenables",
        "TIP_PART_SHOW_SEV_B" => "Activa o desactiva el seguimiento de partes cortables como la Cola.",
        "TIP_PART_HIDE_BRK_T" => "Ocultar partes ya rotas / cortadas",
        "TIP_PART_HIDE_BRK_B" => "ON: quita la parte en cuanto se rompe o corta para mantener el panel limpio. OFF: la deja atenuada marcada con ✓ ROTA / ✓ CORTADA.",
        "TIP_PART_BRK_33_T" => "Rompibles: ≤33% de vida",
        "TIP_PART_BRK_33_B" => "Por defecto: solo aparece cuando le falta un tercio o menos de vida para romperse, evitando saturar la pantalla.",
        "TIP_PART_BRK_DMG_T" => "Rompibles: Al recibir daño",
        "TIP_PART_BRK_DMG_B" => "Aparece en cuanto golpeas esa parte por primera vez (<100% de vida) y mantiene su posición fija.",
        "TIP_PART_BRK_ALL_T" => "Rompibles: Siempre visibles",
        "TIP_PART_BRK_ALL_B" => "Muestra todas las partes rompibles del monstruo desde el principio de la caza (100% de vida).",
        "TIP_PART_BRK_PCT_T" => "Formato rompibles: Píldora %",
        "TIP_PART_BRK_PCT_B" => "Muestra cada parte como píldora compacta con su porcentaje de vida restante.",
        "TIP_PART_BRK_BAR_T" => "Formato rompibles: Barra + %",
        "TIP_PART_BRK_BAR_B" => "Píldora compacta con una mini barra de progreso translúcida en el fondo más su porcentaje.",
        "TIP_PART_BRK_VAL_T" => "Formato rompibles: Valor (x/y)",
        "TIP_PART_BRK_VAL_B" => "Muestra la vida numérica exacta restante sobre el total de la parte (ej. 288/1,200).",
        "TIP_PART_BRK_FULL_T" => "Formato rompibles: Barra llena",
        "TIP_PART_BRK_FULL_B" => "Muestra cada parte rompible como una barra horizontal completa con vida actual/total y porcentaje.",
        "TIP_PART_SEV_ALL_T" => "Cercenables: Siempre visibles",
        "TIP_PART_SEV_ALL_B" => "Por defecto: muestra la Cola (u otra parte cortable) desde el inicio hasta que se corte.",
        "TIP_PART_SEV_DMG_T" => "Cercenables: Al recibir daño",
        "TIP_PART_SEV_DMG_B" => "Solo muestra la parte cercenable una vez que haya recibido su primer golpe de corte (<100%).",
        "TIP_PART_SEV_50_T" => "Cercenables: ≤50% de vida",
        "TIP_PART_SEV_50_B" => "Aparece cuando le falta la mitad o menos de daño de corte para cercenarse.",
        "TIP_PART_SEV_HP_T" => "Formato cercenables: Barra + HP",
        "TIP_PART_SEV_HP_B" => "Barra completa con vida restante, vida total y porcentaje exacto.",
        "TIP_PART_SEV_PCT_T" => "Formato cercenables: Barra + %",
        "TIP_PART_SEV_PCT_B" => "Barra horizontal limpia mostrando únicamente el porcentaje restante.",
        "TIP_PART_SEV_PILL_T" => "Formato cercenables: Píldora %",
        "TIP_PART_SEV_PILL_B" => "Compacta las partes cercenables en píldoras con la misma cuadrícula de 2/3/4 columnas.",
        "TIP_HK_DESIGN_T" => "Tecla principal de Modo Diseño",
        "TIP_HK_DESIGN_B" => "Haz clic y pulsa tu tecla o combinación preferida (ej. F8, Insert o Ctrl+Alt+E) para reemplazar ScrollLock. Pulsa Esc para cancelar.",
        "TIP_HK_PRESETS_T" => "Atajos rápidos sin ScrLk",
        "TIP_HK_PRESETS_B" => "Cambia en 1 clic la tecla principal de Modo Diseño si tu teclado (60%/65%/TKL/laptop) no tiene ScrollLock.",
        "TIP_HK_ALT_T" => "Tecla alternativa de Modo Diseño",
        "TIP_HK_ALT_B" => "Segunda combinación global opcional (por defecto Ctrl+Alt+D) para abrir/cerrar Modo Diseño aunque tu teclado no tenga ScrollLock.",
        "TIP_HK_TOGGLE_T" => "Tecla para mostrar u ocultar overlay",
        "TIP_HK_TOGGLE_B" => "Haz clic y pulsa la tecla para mostrar u ocultar el overlay en combate (por defecto F9).",
        "TIP_HK_RST_T" => "Restablecer atajo por defecto",
        "TIP_HK_RST_B" => "Devuelve este atajo a su tecla predeterminada.",
        "TIP_HK_CLR_T" => "Desactivar tecla alternativa",
        "TIP_HK_CLR_B" => "Deja únicamente la tecla principal asignada para Modo Diseño.",
        // --- Sala / Sync (ES-MX) ---
        "SYNC_STATE_OFF" => "Desconectado (solo lectura local)",
        "SYNC_STATE_UNCONFIGURED" => "Sin configurar — pega una invitación",
        "SYNC_SIMPLE_READY_PRIVATE" => "✓ Relay configurado (privado con token)",
        "SYNC_SIMPLE_READY_PUBLIC" => "✓ Relay configurado y listo",
        "SYNC_SIMPLE_JUST_LINKED" => "✓ ¡Listo! Invitación guardada y activa",
        "SYNC_SIMPLE_LINKED_DESC" => "Ya está configurado: no necesitas pegarla otra vez. Se sincroniza solo al cazar en grupo.",
        "SYNC_SIMPLE_UNCONFIGURED_HINT" => "Pega la invitación de tu grupo una sola vez.",
        "SYNC_SEC_LINKED" => "Invitación vinculada",
        "SYNC_BTN_COPIED_OK" => "✓ ¡Copiada!",
        "SYNC_BTN_CHANGE_INVITE" => "Cambiar",
        "TIP_SYNC_CHANGE_T" => "Reemplazar invitación",
        "TIP_SYNC_CHANGE_B" => "Pega una invitación nueva desde tu portapapeles si cambió la URL o el token del grupo.",
        "SYNC_SIMPLE_AUTO_DESC" => "Al cazar con 2+ amigos, el líder (Slot 0) sincroniza todo automáticamente.",
        "SYNC_SIMPLE_AUTO_TOGGLE" => "Sincronización automática (Auto-Sync)",
        "SYNC_BTN_ADVANCED" => "▸ Opciones avanzadas",
        "SYNC_BTN_SIMPLE" => "▾ Volver a vista simple",
        "SYNC_STATE_SOLO" => "Auto-Sync • Esperando grupo (>1 jugador)",
        "SYNC_STATE_CONNECTING" => "Conectando a la sala...",
        "SYNC_STATE_HOST" => "Host activo • {0}/{1} cazadores",
        "SYNC_STATE_CLIENT" => "Cliente • Host: {0} ({1} ms)",
        "SYNC_STATE_FALLBACK" => "Fallback local (Host sin respuesta)",
        "SYNC_STATE_RECONNECTING" => "Reconectando...",
        "SYNC_STATE_ERROR" => "Error de sincronización",
        "SYNC_SEC_MODE" => "Modo de sincronización",
        "SYNC_SEC_INVITE" => "Invitación rápida (1 clic)",
        "SYNC_SEC_RELAY" => "Servidor Relay (Cloudflare)",
        "SYNC_MODE_OFF" => "Apagado",
        "SYNC_MODE_AUTO" => "Automático",
        "SYNC_MODE_MANUAL" => "Sala manual",
        "SYNC_SEC_TRANSPORT" => "Transporte",
        "SYNC_TRANS_RELAY" => "Relay (Nube)",
        "SYNC_TRANS_DIRECT" => "Directo (LAN / VPN)",
        "SYNC_RELAY_URL" => "URL Relay",
        "SYNC_RELAY_PLACEHOLDER" => "wss://tu-relay.workers.dev/ws",
        "SYNC_RELAY_TOKEN" => "Token",
        "SYNC_TOKEN_PLACEHOLDER" => "Opcional (enmascarado)",
        "SYNC_ROOM_CODE" => "Código sala",
        "SYNC_ROOM_PLACEHOLDER" => "MHW-XXXX",
        "SYNC_LAN_ROLE" => "Rol LAN",
        "SYNC_LAN_HOST" => "Alojar Hub aquí",
        "SYNC_LAN_CLIENT" => "Conectar a IP",
        "SYNC_LAN_IP" => "IP Host",
        "SYNC_LAN_PORT" => "Puerto",
        "SYNC_AUTO_HINT" => "Auto-Sala SHA-256 por Slot 0: se activa solo al haber 2+ jugadores.",
        "SYNC_BTN_COPY" => "Copiar",
        "SYNC_BTN_PASTE" => "Pegar",
        "SYNC_BTN_NEW" => "Nuevo",
        "SYNC_BTN_APPLY" => "Aplicar",
        "SYNC_BTN_COPY_INVITE" => "Copiar invitación",
        "SYNC_BTN_PASTE_INVITE" => "Pegar invitación",
        "SYNC_BTN_CLAIM_HOST" => "Ser Host",
        "SYNC_BTN_RELEASE_HOST" => "Soltar Host",
        "SYNC_BTN_DISCONNECT" => "Desconectar",
        "SYNC_TOAST_COPIED" => "Código copiado al portapapeles",
        "SYNC_TOAST_NEW_CODE" => "Nuevo código generado y copiado",
        "SYNC_TOAST_INVITE_COPIED" => "Invitación copiada al portapapeles",
        "SYNC_TOAST_INVITE_APPLIED" => "Invitación aplicada y guardada",
        "SYNC_TOAST_INVITE_INVALID" => "Invitación inválida en portapapeles",
        "SYNC_TOAST_INVITE_ERR" => "Configura primero una URL Relay válida",
        "SYNC_SEC_RECEIVE" => "Qué recibir del Host (Cliente)",
        "SYNC_OPT_AUTO_HOST" => "Auto-Host al liderar (Slot 0)",
        "SYNC_OPT_MONSTERS" => "Monstruos (HP, partes y estados)",
        "SYNC_OPT_DAMAGE" => "Daño / DPS del grupo",
        "SYNC_OPT_DEATHS" => "Contador de muertes",
        "SYNC_OPT_BADGE" => "Badge HOST / SYNC en overlay",
        "TRAY_SYNC_COPY" => "Copiar código de sala",
        "TRAY_SYNC_DISCONNECT" => "Desconectar sala Sync",
        "TIP_SYNC_COPY_T" => "Copiar sala",
        "TIP_SYNC_COPY_B" => "Copia el código o ID de la sala actual al portapapeles.",
        "TIP_SYNC_OFF_T" => "Sync Apagado",
        "TIP_SYNC_OFF_B" => "Modo 100% offline/local. Cero conexiones de red.",
        "TIP_SYNC_AUTO_T" => "Sync Automático (Recomendado)",
        "TIP_SYNC_AUTO_B" => "Empareja automáticamente a tu grupo en una sala aislada SHA-256 anclada al líder (Slot 0) y no abre conexión si juegas solo.",
        "TIP_SYNC_MANUAL_T" => "Sala Manual por Código",
        "TIP_SYNC_MANUAL_B" => "Usa un código fijo (ej. MHW-7K4P) para mantener una sala privada entre varias misiones o ignorar SOS públicos.",
        "TIP_SYNC_RELAY_T" => "Relay WebSocket (Nube BYOR)",
        "TIP_SYNC_RELAY_B" => "Conecta vía wss:// sin abrir puertos y ocultando IPs reales. Usa tu propio Cloudflare Worker o relay comunitario.",
        "TIP_SYNC_DIRECT_T" => "Modo Directo (LAN / VPN)",
        "TIP_SYNC_DIRECT_B" => "Hub WebSocket embebido en HunterPie.Lite (sin Admin ni servidores externos). Ideal para LAN, Tailscale, Radmin o ZeroTier.",
        "TIP_SYNC_RELAY_URL_T" => "URL del Relay (BYOR)",
        "TIP_SYNC_RELAY_URL_B" => "Dirección ws:// o wss:// del relay WebSocket (o pega una invitación hplite://). Pulsa Enter para aplicar.",
        "TIP_SYNC_TOKEN_T" => "Token secreto del Relay (Opcional)",
        "TIP_SYNC_TOKEN_B" => "Se envía al relay para bloquear desconocidos. Siempre oculto con •••• y no se permite Ctrl+C.",
        "TIP_SYNC_TOKEN_CLR_T" => "Borrar Token",
        "TIP_SYNC_TOKEN_CLR_B" => "Elimina el token guardado y vuelve a aplicar la conexión si está activa.",
        "TIP_SYNC_INV_COPY_T" => "Copiar invitación (1 clic)",
        "TIP_SYNC_INV_COPY_B" => "Genera hplite://wss://...#token (con sala si estás en Manual) para compartirlo solo con tus amigos.",
        "TIP_SYNC_INV_PASTE_T" => "Pegar invitación (1 clic)",
        "TIP_SYNC_INV_PASTE_B" => "Rellena URL Relay, Token y Modo automáticamente desde el portapapeles y se conecta.",
        "TIP_SYNC_ROOM_T" => "Código de Sala",
        "TIP_SYNC_ROOM_B" => "Código compartido entre tu grupo (ej. MHW-7K4P). Pulsa Enter para aplicar.",
        "TIP_SYNC_NEW_T" => "Generar Código Nuevo",
        "TIP_SYNC_NEW_B" => "Crea un código aleatorio MHW-XXXX y lo copia al portapapeles.",
        "TIP_SYNC_PASTE_T" => "Pegar del portapapeles",
        "TIP_SYNC_PASTE_B" => "Pega el contenido filtrado del portapapeles directamente en este campo.",
        "TIP_SYNC_LAN_HOST_T" => "Alojar Hub LAN",
        "TIP_SYNC_LAN_HOST_B" => "Abre el servidor WebSocket embebido en tu PC sin permisos de Administrador.",
        "TIP_SYNC_LAN_CLI_T" => "Conectar a IP LAN/VPN",
        "TIP_SYNC_LAN_CLI_B" => "Se conecta al Hub WebSocket alojado por tu amigo en LAN o VPN virtual.",
        "TIP_SYNC_IP_T" => "IP o Hostname del Hub",
        "TIP_SYNC_IP_B" => "Dirección IP local o de VPN virtual (ej. 100.x.x.x en Tailscale).",
        "TIP_SYNC_PORT_T" => "Puerto TCP del Hub",
        "TIP_SYNC_PORT_B" => "Puerto WebSocket para Modo Directo (por defecto 38472).",
        "TIP_SYNC_APPLY_T" => "Conectar / Aplicar cambios",
        "TIP_SYNC_APPLY_B" => "Guarda los campos editados y reconecta la sesión de Sync.",
        "TIP_SYNC_CLM_T" => "Tomar rol de Host",
        "TIP_SYNC_CLM_B" => "Cambia el emisor autoritativo a tu PC sin cerrar la sala ni desconectar a nadie.",
        "TIP_SYNC_REL_T" => "Soltar rol de Host",
        "TIP_SYNC_REL_B" => "Deja libre el rol de Host para que otro cazador lo tome en la misma sala.",
        "TIP_SYNC_DISC_T" => "Desconectar Sync",
        "TIP_SYNC_DISC_B" => "Cierra la conexión de red y vuelve inmediatamente al modo local.",
        "TIP_SYNC_OPT_AUTO_T" => "Auto-Host al liderar",
        "TIP_SYNC_OPT_AUTO_B" => "Si tu personaje es el líder de grupo (Slot 0), toma automáticamente el rol de Host.",
        "TIP_SYNC_OPT_MON_T" => "Recibir Monstruos del Host",
        "TIP_SYNC_OPT_MON_B" => "Usa HP, captura, furia, partes y estados autoritativos del Host (manteniendo tus filtros e idioma).",
        "TIP_SYNC_OPT_DMG_T" => "Recibir Daño / DPS del Host",
        "TIP_SYNC_OPT_DMG_B" => "Sincroniza daño y cronómetro de grupo del Host (tu fila propia se resalta localmente).",
        "TIP_SYNC_OPT_DTH_T" => "Recibir Contador de Muertes",
        "TIP_SYNC_OPT_DTH_B" => "Muestra el conteo de muertes/carritos sincronizado por el Host.",
        "TIP_SYNC_OPT_BDG_T" => "Badge HOST / SYNC en overlay",
        "TIP_SYNC_OPT_BDG_B" => "Muestra un pequeño indicador HOST, SYNC o LOCAL en la esquina de tus widgets.",
        "TIP_SYNC_SIMPLE_AUTO_T" => "Sincronización Automática",
        "TIP_SYNC_SIMPLE_AUTO_B" => "Cuando está activo, no abre conexión si juegas solo y se empareja automáticamente al juntarte con 2+ cazadores.",
        "TIP_SYNC_ADVANCED_T" => "Opciones avanzadas de Sala / Sync",
        "TIP_SYNC_ADVANCED_B" => "Muestra modo manual por código, URL del relay, token enmascarado y control manual de Host.",
        "TIP_SYNC_SIMPLE_T" => "Volver a vista simple",
        "TIP_SYNC_SIMPLE_B" => "Regresa al modo Plug & Play de 1 clic ocultando las opciones técnicas.",
        // --- Actualizaciones automáticas (ES-MX) ---
        "SETTINGS_SEC_UPDATES" => "Actualizaciones automáticas",
        "SETTINGS_UPD_AUTO" => "Buscar y actualizar si el juego no está abierto",
        "SETTINGS_UPD_MAPS" => "Descargar mapas .map para parches nuevos",
        "SETTINGS_UPD_IDLE" => "Versión actual: v{0}",
        "SETTINGS_UPD_CHECKING" => "Buscando actualizaciones...",
        "SETTINGS_UPD_UPTODATE" => "✓ Al día (v{0})",
        "SETTINGS_UPD_DOWNLOADING" => "Descargando v{0} ({1}%)",
        "SETTINGS_UPD_READY" => "Lista v{0} (se aplica al cerrar)",
        "SETTINGS_UPD_MANUAL" => "Disponible v{0} (instalación manual)",
        "SETTINGS_UPD_APPLYING" => "Aplicando v{0}...",
        "SETTINGS_UPD_RESTARTING" => "Reiniciando en v{0}...",
        "SETTINGS_UPD_ERROR" => "Error al comprobar actualizaciones",
        "SETTINGS_UPD_BTN_CHECK" => "Buscar ahora",
        "SETTINGS_UPD_BTN_CHECKING" => "Comprobando...",
        "SETTINGS_UPD_BTN_APPLY" => "Actualizar v{0}",
        "SETTINGS_UPD_BTN_DOWNLOAD" => "Descargar v{0}",
        "TRAY_UPD_CHECK" => "Buscar actualizaciones",
        "TRAY_UPD_CHECKING" => "Buscando actualizaciones...",
        "TRAY_UPD_DOWNLOADING" => "Descargando v{0} ({1}%)...",
        "TRAY_UPD_APPLY" => "Aplicar actualización v{0} y reiniciar",
        "TRAY_UPD_MANUAL" => "Descargar actualización v{0}",
        "TRAY_UPD_SHORT" => "Update v{0}",
        "UPD_BALLOON_READY_TITLE" => "Actualización disponible",
        "UPD_BALLOON_READY_BODY" => "HunterPie.Lite v{0} lista. Se aplicará al cerrar el juego/app o desde la bandeja.",
        "UPD_BALLOON_MANUAL_BODY" => "HunterPie.Lite v{0} disponible. Carpeta protegida: descárgala desde el menú de la bandeja.",
        "UPD_BALLOON_UPDATED_BODY" => "Actualizado correctamente a HunterPie.Lite v{0}.",
        "UPD_BALLOON_UPTODATE_BODY" => "Ya tienes la última versión (v{0}).",
        "UPD_BALLOON_ERROR_BODY" => "No se pudo actualizar: {0}",
        "UPD_BALLOON_MAP_BODY" => "Mapa de direcciones v{0} descargado automáticamente. Conectando...",
        "TIP_UPD_AUTO_T" => "Actualización automática (Plug & Play)",
        "TIP_UPD_AUTO_B" => "Consulta GitHub Releases al iniciar. Si MH Wilds está cerrado, actualiza y reinicia solo; si estás jugando, avisa en la bandeja y aplica al salir.",
        "TIP_UPD_MAPS_T" => "Auto-descarga de mapas .map",
        "TIP_UPD_MAPS_B" => "Cuando Capcom lanza un parche nuevo de MH Wilds, descarga y valida automáticamente el .map desde GitHub sin esperar un nuevo instalador.",
        "TIP_UPD_ACT_T" => "Buscar o aplicar actualización",
        "TIP_UPD_ACT_B" => "Comprueba manualmente si existe una nueva versión o aplica inmediatamente la actualización ya descargada.",
        _ => key
    };

    private static string GetEnglishUiText(string key) => key switch
    {
        "WIDGET_MONSTERS" => "Monsters",
        "WIDGET_DAMAGE" => "Damage Meter",
        "DESIGN_MODE_BANNER" => "DESIGN MODE — Drag | Edges: stretch | Wheel or +/-: size | Ctrl: opacity | Esc: exit",
        "DESIGN_MODE_CONFIG_BTN" => "⚙ Settings",
        "DESIGN_MODE_EXIT_BTN" => "Save & Exit (Esc)",
        "SETTINGS_TITLE" => "Settings",
        "TAB_MONSTERS" => "Monsters",
        "TAB_DAMAGE" => "Damage / DPS",
        "TAB_SYNC" => "Room / Sync",
        "TAB_GENERAL" => "General",
        "SUBTAB_MON_CARD" => "Card",
        "SUBTAB_MON_AILMENTS" => "Ailments",
        "SUBTAB_MON_PARTS" => "Parts",
        "SETTINGS_SEC_WIDGETS" => "Widgets",
        "SETTINGS_SEC_ELEMENTS" => "Visible Elements",
        "SETTINGS_SEC_WINDOW" => "Display & Visibility",
        "SETTINGS_SEC_APPEARANCE" => "Width, Size & Opacity",
        "SETTINGS_WIDTH_COL" => "Width",
        "SETTINGS_SCALE_COL" => "Scale",
        "SETTINGS_OPACITY_COL" => "Opacity",
        "SETTINGS_PILL_COLUMNS" => "Pill Columns (Ailments & Parts)",
        "SETTINGS_COL_2" => "2 col",
        "SETTINGS_COL_3" => "3 col",
        "SETTINGS_COL_4" => "4 col",
        "SETTINGS_MONITOR_LABEL" => "Display",
        "MONITOR_GAME_AUTO" => "Game (Auto)",
        "MONITOR_ALL" => "All Monitors",
        "MONITOR_SHORT" => "Display",
        "MONITOR_PRIMARY_SHORT" => "Main",
        "SETTINGS_MONSTER_SHORT" => "Monsters",
        "SETTINGS_DAMAGE_SHORT" => "Damage/DPS",
        "SETTINGS_SHOW_MONSTER_ICON" => "Monster Icon",
        "SETTINGS_SHOW_WEAKNESSES" => "Elemental Weaknesses (icons)",
        "SETTINGS_SHOW_PARTS" => "Breakable & Severable Parts",
        "SETTINGS_SHOW_AILMENTS" => "Status Ailments & Buildups",
        "SETTINGS_SHOW_CROWN" => "Monster Crown (Gold/Silver/Mini)",
        "SETTINGS_SHOW_ENRAGE" => "Enrage Indicator",
        "SETTINGS_SHOW_CAPTURE_BADGE" => "CAPTURABLE Status Badge",
        "SETTINGS_SHOW_CAPTURE" => "Capture Line on HP Bar",
        "SETTINGS_SHOW_DECIMALS" => "Show decimal places (.0)",
        "SETTINGS_AIL_WHEN" => "When Pills Appear",
        "AIL_VIS_STICKY" => "Sticky once hit",
        "AIL_VIS_ACTIVE" => "While applying",
        "AIL_VIS_PROC" => "Only when active",
        "AIL_VIS_ALWAYS" => "Always",
        "SETTINGS_AIL_AUTOHIDE" => "Auto-hide idle statuses (20s)",
        "SETTINGS_PART_AUTOHIDE" => "Auto-hide untouched parts (20s)",
        "SETTINGS_AIL_HOW" => "Display Format",
        "AIL_STYLE_SMART" => "Smart",
        "AIL_STYLE_PCT" => "All %",
        "AIL_STYLE_VAL" => "Values",
        "AIL_STYLE_BAR" => "Bar + %",
        "SETTINGS_AIL_PULSE" => "Gold pulse when almost ready",
        "SETTINGS_AIL_ICONS" => "Status ailment icons",
        "SETTINGS_AIL_SELECT" => "Visible Ailments (click to toggle)",
        "SETTINGS_AIL_TRAPS" => "Traps",
        "SETTINGS_AIL_FLAYER" => "Flayer",
        "SETTINGS_SHOW_WEAPON_ICON" => "Weapon Icon",
        "SETTINGS_SHOW_WEAPON_NAME" => "Weapon Name",
        "SETTINGS_SHOW_HR" => "Show Hunter Rank (HR)",
        "RANK_SHORT" => "HR",
        "TIP_SHOW_HR_T" => "Hunter Rank (HR)",
        "TIP_SHOW_HR_B" => "Displays each hunter's Hunter Rank (HR) badge next to their damage percentage (also synced from Host).",
        "SETTINGS_SHOW_AFFINITY" => "Show Affinity (%)",
        "AFFINITY_SHORT" => "AFF",
        "TIP_SHOW_AFFINITY_T" => "Player Affinity (%)",
        "TIP_SHOW_AFFINITY_B" => "Displays each hunter's live affinity (%) badge in the damage meter (updates with active skills and syncs from Host).",
        "SETTINGS_SHOW_DPS" => "Show DPS/s",
        "SETTINGS_SHOW_PCT" => "Show Percentage (%)",
        "SETTINGS_SHOW_NPCS" => "Show NPCs / Companions",
        "SETTINGS_ONLY_COMBAT" => "Show Only During Combat",
        "SETTINGS_PLATFORM_SEC" => "Player Platform",
        "PLATFORM_MODE_HIDDEN" => "Hidden",
        "PLATFORM_MODE_ICON" => "Icon",
        "PLATFORM_MODE_LABEL" => "Label",
        "PLATFORM_MODE_BOTH" => "Both",
        "TIP_PLT_HIDDEN_T" => "Hide Platform",
        "TIP_PLT_HIDDEN_B" => "Hides the platform indicator next to each hunter's name (minimalist layout).",
        "TIP_PLT_ICON_T" => "Platform Icon",
        "TIP_PLT_ICON_B" => "Shows a compact vector icon for Steam, PlayStation, or Xbox next to the hunter's name (also synced from Host).",
        "TIP_PLT_LABEL_T" => "Platform Label",
        "TIP_PLT_LABEL_B" => "Shows a compact badge (PC, PS5, or XBOX) next to the hunter's name (also synced from Host).",
        "TIP_PLT_BOTH_T" => "Icon & Label",
        "TIP_PLT_BOTH_B" => "Shows both the vector icon and text label (PC, PS5, or XBOX) in a compact pill.",
        "SETTINGS_SEC_BEHAVIOR" => "Behavior",
        "SETTINGS_SEC_PERF" => "Performance & Language",
        "SETTINGS_MONSTER_WIDGET" => "Monsters (HP / Parts / Ailments)",
        "SETTINGS_DAMAGE_WIDGET" => "Damage / DPS Meter",
        "SETTINGS_POLLING_SHORT" => "Scan Rate",
        "SETTINGS_FPS_SHORT" => "Max Overlay FPS",
        "SETTINGS_RESET_BTN" => "Reset Layout",
        "SETTINGS_CONFIG_BTN" => "Open JSON",
        "SETTINGS_LOG_BTN" => "Open Log",
        "SETTINGS_SEC_HOTKEYS" => "Keyboard Hotkeys",
        "SETTINGS_HK_DESIGN" => "Design Mode",
        "SETTINGS_HK_PRESETS" => "Quick",
        "SETTINGS_HK_DESIGN_ALT" => "Alternative",
        "SETTINGS_HK_TOGGLE" => "Toggle Overlay",
        "SETTINGS_HK_PRESS" => "Press a key... (Esc)",
        "SETTINGS_HK_NONE" => "Disabled",
        "SETTINGS_HK_INVALID" => "Use F1-F12, Insert, Pause, ScrLk, or Ctrl/Alt + key",
        "SETTINGS_HK_CONFLICT" => "That key is already assigned to another action",
        "SETTINGS_HK_IN_USE" => "Hotkey is already in use by another Windows app",
        "TARGET_SHORT_MARKED" => "Marked",
        "TARGET_SHORT_LOCKON" => "Lock-on",
        "TARGET_SHORT_AUTO" => "Auto",
        "TARGET_SHORT_ALL" => "All",
        "DPS_SHORT_FIRST_HIT" => "First Hit → End",
        "DPS_SHORT_ACTIVE" => "Active Combat",
        "SETTINGS_OW_RESET_SEC" => "Open-World / Expedition Reset",
        "OW_RESET_NEXT" => "On next monster",
        "OW_RESET_KILL" => "On kill",
        "OW_RESET_MAP" => "Manual / Map",
        "SETTINGS_RESET_DMG_BTN" => "↻ Reset Damage Counter",
        "WAITING_GAME" => "Waiting for Monster Hunter Wilds...",
        "DEMO_MODE_TAG" => "DEMO",
        "TOTAL_DAMAGE" => "Total Damage",
        "CAPTURABLE" => "CAPTURABLE",
        "ENRAGED" => "ENRAGED",
        "CROWN_GOLD" => "Gold Crown",
        "CROWN_SILVER" => "Silver Crown",
        "CROWN_MINI" => "Mini Crown",
        "PARTS_HEADER" => "Parts",
        "SEVERABLE_HEADER" => "Severable",
        "BREAKABLE_HEADER" => "Breakable Parts (≤33%)",
        "BREAKABLE_HEADER_HALF" => "Breakable Parts (≤50%)",
        "BREAKABLE_HEADER_DAMAGED" => "Damaged Parts",
        "BREAKABLE_HEADER_ALL" => "Breakable Parts",
        "PART_BROKEN_BADGE" => "✓ BROKEN",
        "PART_BROKEN_SHORT" => "✓ BRK",
        "PART_SEVERED_BADGE" => "✓ SEVERED",
        "PART_SEVERED_SHORT" => "✓ SEV",
        "SETTINGS_SEC_BREAKABLE" => "Breakable Parts",
        "SETTINGS_SEC_SEVERABLE" => "Severable Parts (Tail, etc.)",
        "SETTINGS_SHOW_BREAKABLE" => "Show breakable parts",
        "SETTINGS_SHOW_SEVERABLE" => "Show severable parts",
        "SETTINGS_HIDE_BROKEN" => "Hide already broken / severed parts",
        "SETTINGS_PART_WHEN" => "When Parts Appear",
        "SETTINGS_PART_HOW" => "Display Style",
        "PART_BRK_VIS_33" => "≤33%",
        "PART_BRK_VIS_50" => "≤50%",
        "PART_BRK_VIS_DMG" => "On hit",
        "PART_BRK_VIS_ALL" => "Always",
        "PART_BRK_STY_PCT" => "Pill %",
        "PART_BRK_STY_BAR" => "Bar + %",
        "PART_BRK_STY_VAL" => "Values",
        "PART_BRK_STY_FULL" => "Full bar",
        "PART_SEV_VIS_ALL" => "Always",
        "PART_SEV_VIS_DMG" => "On hit",
        "PART_SEV_VIS_50" => "≤50%",
        "PART_SEV_VIS_33" => "≤33%",
        "PART_SEV_STY_HP" => "Bar + HP",
        "PART_SEV_STY_PCT" => "Bar + %",
        "PART_SEV_STY_PILL" => "Pill %",
        "AILMENTS_HEADER" => "Statuses & Buildups",
        "HIT_LEFT_ONE" => "1 left",
        "HITS_LEFT_FMT" => "{0} left",
        "BREAKS" => "Brk",
        "TRAY_DESIGN_MODE" => "Design Mode & Settings (ScrollLock)",
        "TRAY_DESIGN_MODE_BASE" => "Design Mode & Settings",
        "TRAY_SHOW_OVERLAY" => "Show Overlay (F9)",
        "TRAY_SHOW_OVERLAY_BASE" => "Show Overlay",
        "TRAY_SHOW_MONSTERS" => "Widget: Monsters (HP/Parts/Ailments)",
        "TRAY_SHOW_DAMAGE" => "Widget: Damage / DPS",
        "TRAY_SHOW_ZERO_AILMENTS" => "Show 0% Ailments",
        "TRAY_SHOW_FLAYER_AILMENT" => "Show Flayer Ailment",
        "TRAY_HIDE_UNFOCUSED" => "Hide when game loses focus",
        "TRAY_HIDE_GAME_UI" => "Hide when in-game menus are open",
        "TRAY_TARGET_FILTER" => "Monster Filter",
        "TARGET_MARKED_QUEST" => "Marked / Quest Target Only (Recommended)",
        "TARGET_LOCKON_ONLY" => "Strictly Marked Only (Lock-on)",
        "TARGET_AUTO_INFER" => "Auto (HunterPie Infer)",
        "TARGET_ALL" => "All Monsters in Zone",
        "TRAY_DPS_MODE" => "DPS Calculation",
        "DPS_FIRST_HIT_TO_DEATH" => "First Hit to Death/Capture (Standard)",
        "DPS_ACTIVE_COMBAT" => "Active Combat Only (pauses at camp/cart)",
        "TRAY_DEMO_MODE" => "Demo Mode (preview without game)",
        "TRAY_LANGUAGE" => "Language",
        "TRAY_POLLING" => "Scan Polling Rate",
        "TRAY_MAX_FPS" => "Max Overlay FPS",
        "TRAY_RESET_LAYOUT" => "Reset Widget Positions",
        "TRAY_OPEN_CONFIG" => "Open lite-config.json",
        "TRAY_OPEN_LOG" => "Open Log File",
        "TRAY_EXIT" => "Exit HunterPie.Lite",
        "STATUS_ATTACHED" => "Attached to Monster Hunter Wilds (Read-Only)",
        "STATUS_WAITING" => "Waiting for Monster Hunter Wilds...",
        "STATUS_ADMIN_NEEDED" => "Access denied reading game — run as Administrator if needed",
        "STATUS_UNSUPPORTED_PATCH" => "MH Wilds patch not mapped yet — place updated .map in Address/",
        // --- Tooltips (EN-US) ---
        "TIP_M_ENABLED_T" => "Monsters Widget",
        "TIP_M_ENABLED_B" => "Shows or hides monster HP cards, elemental weaknesses, status ailments, and part trackers.",
        "TIP_D_ENABLED_T" => "Damage / DPS Widget",
        "TIP_D_ENABLED_B" => "Shows or hides the party total damage, contribution %, and DPS meter.",
        "TIP_WIDTH_T" => "Horizontal Widget Width",
        "TIP_WIDTH_B" => "Stretches or shrinks the card width without scaling font size. You can also drag the widget's left or right edge directly.",
        "TIP_SCALE_T" => "Overall Scale",
        "TIP_SCALE_B" => "Proportionally scales the entire widget (wheel-free alternative to mouse wheel or +/- keys).",
        "TIP_OPACITY_T" => "Widget Opacity",
        "TIP_OPACITY_B" => "Controls widget transparency (alternative to Ctrl + wheel or Ctrl + +/-).",
        "TIP_FILTER_MARKED_T" => "Filter: Marked (Recommended)",
        "TIP_FILTER_MARKED_B" => "Shows your locked-on monster; falls back to the quest target or actively fought monster.",
        "TIP_FILTER_LOCKON_T" => "Filter: Lock-on Only",
        "TIP_FILTER_LOCKON_B" => "Strict mode: only displays the monster currently locked-on in-game.",
        "TIP_FILTER_AUTO_T" => "Filter: Auto Infer",
        "TIP_FILTER_AUTO_B" => "Uses HunterPie's weighted inference: locked-on monster or nearest/damaged monster within 80 m.",
        "TIP_FILTER_ALL_T" => "Filter: All in Zone",
        "TIP_FILTER_ALL_B" => "Displays up to 3 living large monsters currently in the map at once.",
        "TIP_WEAK_T" => "Elemental Weaknesses",
        "TIP_WEAK_B" => "Shows the monster's elemental weakness icons (Fire, Water, Ice, Thunder, Dragon) above the HP bar.",
        "TIP_PARTS_T" => "Breakable & Severable Parts",
        "TIP_PARTS_B" => "Shows severable parts (e.g. Tail) as HP bars and breakable parts (≤33% HP) as pinned pills until broken.",
        "TIP_AILS_T" => "Status Ailments & Buildups",
        "TIP_AILS_B" => "Displays status ailments and mechanics (Parry, Power Clash, Mount, Flash, Paralysis, etc.) below the HP bar.",
        "TIP_CROWN_T" => "Monster Crowns",
        "TIP_CROWN_B" => "Shows Gold ★, Silver ☆, or Mini ▾ crown icons and colors next to the monster name.",
        "TIP_ENRAGE_T" => "Enrage Indicator",
        "TIP_ENRAGE_B" => "Highlights the card border in orange and shows the timer while the monster is enraged.",
        "TIP_CAP_BADGE_T" => "CAPTURABLE Status Badge",
        "TIP_CAP_BADGE_B" => "Displays the cyan CAPTURABLE badge next to the monster name once it reaches capture range.",
        "TIP_CAP_T" => "Capture Marker Line",
        "TIP_CAP_B" => "Draws the vertical cyan threshold line on the HP bar. Turn OFF for a clean HP bar while keeping only the CAPTURABLE badge.",
        "TIP_MONSTER_ICON_T" => "Monster Icon",
        "TIP_MONSTER_ICON_B" => "Displays the official MH Wilds monster icon in the top-left corner of each monster card.",
        "TIP_DECIMALS_T" => "Show Decimal Places (.0)",
        "TIP_DECIMALS_B" => "ON: formats HP, percentages, and DPS with 1 decimal (e.g. 18,525.0 • 65.0% • 131.6/s). OFF: rounds to crisp whole integers (18,525 • 65% • 132/s).",
        "TIP_AVIS_STICKY_T" => "When: Sticky Once Hit",
        "TIP_AVIS_STICKY_B" => "Hidden at 0%. Each pill appears on first hit/effect and stays pinned in its slot for the rest of the hunt.",
        "TIP_AVIS_ACTIVE_T" => "When: While Applying (>0%)",
        "TIP_AVIS_ACTIVE_B" => "Visible only while building (>0%) or actively running. Hides cleanly when back at 0% even after prior procs.",
        "TIP_AVIS_PROC_T" => "When: Only When Triggered",
        "TIP_AVIS_PROC_B" => "Skips partial buildup: only displays pills once the status effect actually activates or triggers.",
        "TIP_AVIS_ALWAYS_T" => "When: Always Visible",
        "TIP_AVIS_ALWAYS_B" => "Shows all enabled status ailments from the start of the hunt, even at 0%.",
        "TIP_AIL_AUTOHIDE_T" => "Auto-Hide Idle Statuses",
        "TIP_AIL_AUTOHIDE_B" => "Automatically hides non-active status pills if their buildup hasn't changed for 20 seconds.",
        "TIP_PART_AUTOHIDE_T" => "Auto-Hide Untouched Parts",
        "TIP_PART_AUTOHIDE_B" => "Automatically hides parts that haven't taken damage in the last 20 seconds to keep the card uncluttered.",
        "TIP_PART_BRK_50_T" => "Breakables: ≤50% HP",
        "TIP_PART_BRK_50_B" => "Appears once half or less HP remains before the part breaks.",
        "TIP_PART_SEV_33_T" => "Severables: ≤33% HP",
        "TIP_PART_SEV_33_B" => "Only appears once 1/3 or less sever HP remains before the tail cuts off.",
        "TIP_ASTY_SMART_T" => "Format: Smart",
        "TIP_ASTY_SMART_B" => "Shows estimated hits for Parry & ~Power Clash in solo hunts; switches automatically to true % in multiplayer (and always for Mount).",
        "TIP_ASTY_PCT_T" => "Format: All %",
        "TIP_ASTY_PCT_B" => "Displays all buildup statuses strictly as percentages (0%–100%).",
        "TIP_ASTY_VAL_T" => "Format: Raw Values",
        "TIP_ASTY_VAL_B" => "Displays raw buildup numbers and thresholds (e.g. 200/301).",
        "TIP_ASTY_BAR_T" => "Format: Bar + %",
        "TIP_ASTY_BAR_B" => "Adds a translucent mini progress bar inside each pill alongside smart text.",
        "TIP_PILL_COLS_T" => "Pill Columns (2 / 3 / 4)",
        "TIP_PILL_COLS_B" => "Controls how many pills fit per row for Ailments and Breakable Parts. Auto-widens cleanly when switching columns; stretch freely anytime.",
        "TIP_PULSE_T" => "Almost-Ready Gold Pulse",
        "TIP_PULSE_B" => "Pulses the pill in luminous gold when 1 hit remains or buildup reaches ≥80%.",
        "TIP_AIL_ICONS_T" => "Status Ailment Icons",
        "TIP_AIL_ICONS_B" => "Draws each status/mechanic vector icon on the left side of its pill.",
        "TIP_AIL_TOGGLE_T" => "Toggle Individual Ailment",
        "TIP_AIL_TOGGLE_B" => "Click to enable (ON) or hide (OFF) this specific status ailment on the monster card.",
        "TIP_DPS_FIRST_HIT_T" => "DPS: First Hit → End (Standard)",
        "TIP_DPS_FIRST_HIT_B" => "Starts the clock on the first hit to the monster and freezes on kill/capture. Includes healing, chasing, and camp downtime — reflects true hunt DPS.",
        "TIP_DPS_ACTIVE_T" => "DPS: Active Combat Only",
        "TIP_DPS_ACTIVE_B" => "Counts only seconds while actively dealing damage. Pauses automatically after 10s of idle/camp/cart downtime until your next hit.",
        "TIP_OW_NEXT_T" => "Open World: Reset on Next Monster",
        "TIP_OW_NEXT_B" => "Recommended. Keeps the final frozen summary while carving an open-world monster, then resets to 0 on your first hit to the next monster. Multi-target quests always sum all quest targets.",
        "TIP_OW_KILL_T" => "Open World: Reset Immediately on Kill",
        "TIP_OW_KILL_B" => "Resets damage and timer to 0 immediately when an open-world monster dies or is captured. Multi-target quests still sum the full quest.",
        "TIP_OW_MAP_T" => "Open World: Manual / Whole Map",
        "TIP_OW_MAP_B" => "Accumulates damage across all monsters hunted in the same expedition until changing map, starting a quest, or pressing Reset Damage Counter.",
        "TIP_RESET_DMG_T" => "Reset Damage Counter",
        "TIP_RESET_DMG_B" => "Resets displayed damage and DPS timer to 0 immediately (handy for open-world roaming or the Training Area).",
        "TIP_WICON_T" => "Weapon Icon",
        "TIP_WICON_B" => "Displays each hunter's official weapon vector icon to the left of their row.",
        "TIP_WNAME_T" => "Weapon Name",
        "TIP_WNAME_B" => "Shows the weapon name in brackets next to each player's name.",
        "TIP_SHOW_DPS_T" => "Show DPS/s",
        "TIP_SHOW_DPS_B" => "Displays each player's live damage per second below their name.",
        "TIP_SHOW_PCT_T" => "Show Percentage (%)",
        "TIP_SHOW_PCT_B" => "Shows each player's percentage share of total party damage.",
        "TIP_NPCS_T" => "Show NPCs / Companions",
        "TIP_NPCS_B" => "Includes or hides AI support hunters / companions in the damage meter.",
        "TIP_ONLY_COMBAT_T" => "Show Only During Combat",
        "TIP_ONLY_COMBAT_B" => "Keeps the damage meter hidden until at least 1 point of damage is dealt.",
        "TIP_MONITOR_T" => "Display / Multi-Monitor Support",
        "TIP_MONITOR_B" => "Choose where the overlay renders: 'Game (Auto)' tracks MH Wilds; picking your 2nd monitor moves all widgets there with zero G-Sync/FPS impact on your main display; 'All Monitors' spans every screen so you can place widgets across monitors.",
        "TIP_UNFOCUSED_T" => "Hide When Game Unfocused",
        "TIP_UNFOCUSED_B" => "Hides the overlay when you Alt+Tab away from MH Wilds. Turn OFF if using a 2nd monitor and you want it always visible.",
        "TIP_GAMEUI_T" => "Hide on Game Menus",
        "TIP_GAMEUI_B" => "Automatically hides widgets while in-game menus, maps, or dialogues are open.",
        "TIP_DEMO_T" => "Demo Mode (Preview)",
        "TIP_DEMO_B" => "Generates live sample hunt data so you can configure and preview widgets without running MH Wilds.",
        "TIP_POLL_T" => "Memory Scan Rate",
        "TIP_POLL_B" => "How often game memory is read (strictly read-only). 100 ms balances responsiveness and ultra-low CPU.",
        "TIP_FPS_T" => "Max Overlay FPS",
        "TIP_FPS_B" => "Maximum redraw rate when values change (0 FPS when idle). 20–30 FPS is smooth with near-zero GPU usage.",
        "TIP_LANG_T" => "Application Language",
        "TIP_LANG_B" => "Switches UI, monster, part, weapon, and status names on the fly.",
        "TIP_RESET_T" => "Reset Layout",
        "TIP_RESET_B" => "Restores position, width, scale, and opacity of all widgets to defaults.",
        "TIP_CFG_T" => "Open Config JSON",
        "TIP_CFG_B" => "Opens lite-config.json to inspect or back up your saved settings.",
        "TIP_LOG_T" => "Open Log File",
        "TIP_LOG_B" => "Opens HunterPie.Lite.log to check game attachment status and diagnostics.",
        "TIP_PANEL_SCALE_T" => "Settings Panel Size",
        "TIP_PANEL_SCALE_B" => "Scales this settings window (75%–220%). You can also scroll the mouse wheel over this panel or press +/- keys.",
        "TIP_VERSION_EGG_T" => "HunterPie.Lite",
        "TIP_VERSION_EGG_B" => "Do you hear a cool pigeon with sunglasses & $20 nearby...? (3x click)",
        "TIP_PART_SHOW_BRK_T" => "Show Breakable Parts",
        "TIP_PART_SHOW_BRK_B" => "Enables or hides tracking for breakable monster parts (Head, Forelegs, Wings, Horns, etc.).",
        "TIP_PART_SHOW_SEV_T" => "Show Severable Parts",
        "TIP_PART_SHOW_SEV_B" => "Enables or hides tracking for severable parts such as the Tail.",
        "TIP_PART_HIDE_BRK_T" => "Hide Broken / Severed Parts",
        "TIP_PART_HIDE_BRK_B" => "ON: removes parts as soon as they break/sever to keep the card clean. OFF: keeps them dimmed as ✓ BROKEN / ✓ SEVERED.",
        "TIP_PART_BRK_33_T" => "Breakables: ≤33% HP",
        "TIP_PART_BRK_33_B" => "Default: appears once 1/3 or less HP remains before breaking, avoiding visual clutter.",
        "TIP_PART_BRK_DMG_T" => "Breakables: On First Hit",
        "TIP_PART_BRK_DMG_B" => "Appears as soon as the part takes damage (<100% HP) and stays pinned in place.",
        "TIP_PART_BRK_ALL_T" => "Breakables: Always Visible",
        "TIP_PART_BRK_ALL_B" => "Displays every breakable part from the start of the hunt (even at 100% HP).",
        "TIP_PART_BRK_PCT_T" => "Breakable Style: Pill %",
        "TIP_PART_BRK_PCT_B" => "Compact pill displaying the remaining break percentage.",
        "TIP_PART_BRK_BAR_T" => "Breakable Style: Bar + %",
        "TIP_PART_BRK_BAR_B" => "Compact pill with a translucent mini HP progress bar and percentage.",
        "TIP_PART_BRK_VAL_T" => "Breakable Style: Raw Values",
        "TIP_PART_BRK_VAL_B" => "Compact pill displaying exact remaining / total part HP (e.g. 288/1,200).",
        "TIP_PART_BRK_FULL_T" => "Breakable Style: Full Bar",
        "TIP_PART_BRK_FULL_B" => "Full-width horizontal progress bar with current/max HP and percentage.",
        "TIP_PART_SEV_ALL_T" => "Severables: Always Visible",
        "TIP_PART_SEV_ALL_B" => "Default: displays severable parts (Tail) from the start until severed.",
        "TIP_PART_SEV_DMG_T" => "Severables: On First Hit",
        "TIP_PART_SEV_DMG_B" => "Shows severable parts only after they take sever damage (<100% HP).",
        "TIP_PART_SEV_50_T" => "Severables: ≤50% HP",
        "TIP_PART_SEV_50_B" => "Shows severable parts once half or less sever HP remains.",
        "TIP_PART_SEV_HP_T" => "Severable Style: Bar + HP",
        "TIP_PART_SEV_HP_B" => "Full-width bar showing remaining HP, max HP, and exact percentage.",
        "TIP_PART_SEV_PCT_T" => "Severable Style: Bar + %",
        "TIP_PART_SEV_PCT_B" => "Clean full-width bar showing only the remaining percentage.",
        "TIP_PART_SEV_PILL_T" => "Severable Style: Pill %",
        "TIP_PART_SEV_PILL_B" => "Compact pill layout matching the 2/3/4-column grid.",
        "TIP_HK_DESIGN_T" => "Primary Design Mode Hotkey",
        "TIP_HK_DESIGN_B" => "Click and press your preferred key or combo (e.g. F8, Insert, or Ctrl+Alt+E) to replace ScrollLock. Press Esc to cancel.",
        "TIP_HK_PRESETS_T" => "Quick Presets (No ScrLk Needed)",
        "TIP_HK_PRESETS_B" => "One-click presets for primary Design Mode hotkey on 60%/65%/TKL/laptop keyboards without ScrollLock.",
        "TIP_HK_ALT_T" => "Alternative Design Mode Hotkey",
        "TIP_HK_ALT_B" => "Optional secondary global shortcut (default: Ctrl+Alt+D) to toggle Design Mode even without a ScrollLock key.",
        "TIP_HK_TOGGLE_T" => "Show/Hide Overlay Hotkey",
        "TIP_HK_TOGGLE_B" => "Click and press a key to toggle overlay visibility during hunts (default: F9).",
        "TIP_HK_RST_T" => "Reset Default Hotkey",
        "TIP_HK_RST_B" => "Restores this hotkey to its default binding.",
        "TIP_HK_CLR_T" => "Disable Alternative Hotkey",
        "TIP_HK_CLR_B" => "Clears the alternative shortcut so only the primary Design Mode hotkey is active.",
        // --- Room / Sync (EN-US) ---
        "SYNC_STATE_OFF" => "Disconnected (local read-only)",
        "SYNC_STATE_UNCONFIGURED" => "Not configured — paste an invite",
        "SYNC_SIMPLE_READY_PRIVATE" => "✓ Relay configured (private token)",
        "SYNC_SIMPLE_READY_PUBLIC" => "✓ Relay configured and ready",
        "SYNC_SIMPLE_JUST_LINKED" => "✓ Done! Invite saved and active",
        "SYNC_SIMPLE_LINKED_DESC" => "All set: no need to paste it again. Syncs automatically when hunting in a group.",
        "SYNC_SIMPLE_UNCONFIGURED_HINT" => "Paste your party invite once to get started.",
        "SYNC_SEC_LINKED" => "Linked Invite",
        "SYNC_BTN_COPIED_OK" => "✓ Copied!",
        "SYNC_BTN_CHANGE_INVITE" => "Change",
        "TIP_SYNC_CHANGE_T" => "Replace Invite",
        "TIP_SYNC_CHANGE_B" => "Paste a new invite from your clipboard if the relay URL or group token changed.",
        "SYNC_SIMPLE_AUTO_DESC" => "When hunting with 2+ friends, the leader (Slot 0) syncs everything automatically.",
        "SYNC_SIMPLE_AUTO_TOGGLE" => "Automatic sync (Auto-Sync)",
        "SYNC_BTN_ADVANCED" => "▸ Advanced options",
        "SYNC_BTN_SIMPLE" => "▾ Back to simple view",
        "SYNC_STATE_SOLO" => "Auto-Sync • Waiting for party (>1 player)",
        "SYNC_STATE_CONNECTING" => "Connecting to room...",
        "SYNC_STATE_HOST" => "Hosting • {0}/{1} hunters",
        "SYNC_STATE_CLIENT" => "Client • Host: {0} ({1} ms)",
        "SYNC_STATE_FALLBACK" => "Local fallback (Host timed out)",
        "SYNC_STATE_RECONNECTING" => "Reconnecting...",
        "SYNC_STATE_ERROR" => "Sync error",
        "SYNC_SEC_MODE" => "Sync Mode",
        "SYNC_SEC_INVITE" => "Quick Invite (1-Click)",
        "SYNC_SEC_RELAY" => "Relay Server (Cloudflare)",
        "SYNC_MODE_OFF" => "Off",
        "SYNC_MODE_AUTO" => "Auto",
        "SYNC_MODE_MANUAL" => "Manual Room",
        "SYNC_SEC_TRANSPORT" => "Transport",
        "SYNC_TRANS_RELAY" => "Relay (Cloud)",
        "SYNC_TRANS_DIRECT" => "Direct (LAN / VPN)",
        "SYNC_RELAY_URL" => "Relay URL",
        "SYNC_RELAY_PLACEHOLDER" => "wss://your-relay.workers.dev/ws",
        "SYNC_RELAY_TOKEN" => "Token",
        "SYNC_TOKEN_PLACEHOLDER" => "Optional (masked)",
        "SYNC_ROOM_CODE" => "Room Code",
        "SYNC_ROOM_PLACEHOLDER" => "MHW-XXXX",
        "SYNC_LAN_ROLE" => "LAN Role",
        "SYNC_LAN_HOST" => "Host Hub here",
        "SYNC_LAN_CLIENT" => "Connect to IP",
        "SYNC_LAN_IP" => "Host IP",
        "SYNC_LAN_PORT" => "Port",
        "SYNC_AUTO_HINT" => "SHA-256 Auto-Room anchored to Slot 0: connects only with 2+ humans.",
        "SYNC_BTN_COPY" => "Copy",
        "SYNC_BTN_PASTE" => "Paste",
        "SYNC_BTN_NEW" => "New",
        "SYNC_BTN_APPLY" => "Apply",
        "SYNC_BTN_COPY_INVITE" => "Copy Invite",
        "SYNC_BTN_PASTE_INVITE" => "Paste Invite",
        "SYNC_BTN_CLAIM_HOST" => "Claim Host",
        "SYNC_BTN_RELEASE_HOST" => "Release Host",
        "SYNC_BTN_DISCONNECT" => "Disconnect",
        "SYNC_TOAST_COPIED" => "Room code copied to clipboard",
        "SYNC_TOAST_NEW_CODE" => "New code generated & copied",
        "SYNC_TOAST_INVITE_COPIED" => "Invite copied to clipboard",
        "SYNC_TOAST_INVITE_APPLIED" => "Invite applied & saved",
        "SYNC_TOAST_INVITE_INVALID" => "Invalid invite in clipboard",
        "SYNC_TOAST_INVITE_ERR" => "Set a valid Relay URL first",
        "SYNC_SEC_RECEIVE" => "Receive from Host (Client)",
        "SYNC_OPT_AUTO_HOST" => "Auto-Host when leading (Slot 0)",
        "SYNC_OPT_MONSTERS" => "Monsters (HP, parts & ailments)",
        "SYNC_OPT_DAMAGE" => "Party Damage / DPS",
        "SYNC_OPT_DEATHS" => "Quest death counter",
        "SYNC_OPT_BADGE" => "HOST / SYNC overlay badge",
        "TRAY_SYNC_COPY" => "Copy Room Code",
        "TRAY_SYNC_DISCONNECT" => "Disconnect Sync Room",
        "TIP_SYNC_COPY_T" => "Copy Room Code",
        "TIP_SYNC_COPY_B" => "Copies the active room code/ID to your clipboard.",
        "TIP_SYNC_OFF_T" => "Sync Off",
        "TIP_SYNC_OFF_B" => "100% offline/local mode. Zero network connections.",
        "TIP_SYNC_AUTO_T" => "Auto-Sync (Recommended)",
        "TIP_SYNC_AUTO_B" => "Automatically isolates your party in a SHA-256 room anchored to Slot 0; stays disconnected when solo.",
        "TIP_SYNC_MANUAL_T" => "Manual Room Code",
        "TIP_SYNC_MANUAL_B" => "Use a fixed code (e.g. MHW-7K4P) to stay in a private room across quests or ignore public SOS.",
        "TIP_SYNC_RELAY_T" => "WebSocket Relay (BYOR Cloud)",
        "TIP_SYNC_RELAY_B" => "Connects via wss:// with zero port forwarding and hidden IPs using your own Cloudflare Worker or community relay.",
        "TIP_SYNC_DIRECT_T" => "Direct Mode (LAN / VPN)",
        "TIP_SYNC_DIRECT_B" => "Embedded WebSocket Hub inside HunterPie.Lite (non-admin, zero cloud). Great for LAN, Tailscale, Radmin, or ZeroTier.",
        "TIP_SYNC_RELAY_URL_T" => "Relay URL (BYOR)",
        "TIP_SYNC_RELAY_URL_B" => "ws:// or wss:// URL of your WebSocket relay (or paste an hplite:// invite). Press Enter to apply.",
        "TIP_SYNC_TOKEN_T" => "Optional Relay Secret Token",
        "TIP_SYNC_TOKEN_B" => "Sent to the relay to block strangers. Always masked with •••• and Ctrl+C is disabled.",
        "TIP_SYNC_TOKEN_CLR_T" => "Clear Token",
        "TIP_SYNC_TOKEN_CLR_B" => "Clears the saved token and reapplies the connection if active.",
        "TIP_SYNC_INV_COPY_T" => "Copy Invite (1-click)",
        "TIP_SYNC_INV_COPY_B" => "Generates hplite://wss://...#token (including room in Manual mode) to share privately with friends.",
        "TIP_SYNC_INV_PASTE_T" => "Paste Invite (1-click)",
        "TIP_SYNC_INV_PASTE_B" => "Fills Relay URL, Token, and Mode automatically from your clipboard and connects.",
        "TIP_SYNC_ROOM_T" => "Room Code",
        "TIP_SYNC_ROOM_B" => "Shared room identifier for your group (e.g. MHW-7K4P). Press Enter to apply.",
        "TIP_SYNC_NEW_T" => "Generate New Code",
        "TIP_SYNC_NEW_B" => "Creates a random MHW-XXXX code and copies it to the clipboard.",
        "TIP_SYNC_PASTE_T" => "Paste from Clipboard",
        "TIP_SYNC_PASTE_B" => "Pastes filtered text from your clipboard straight into this field.",
        "TIP_SYNC_LAN_HOST_T" => "Host LAN Hub",
        "TIP_SYNC_LAN_HOST_B" => "Starts the embedded WebSocket hub on this PC without Admin rights.",
        "TIP_SYNC_LAN_CLI_T" => "Connect to LAN/VPN IP",
        "TIP_SYNC_LAN_CLI_B" => "Connects to a friend's embedded hub over LAN or virtual VPN.",
        "TIP_SYNC_IP_T" => "Hub IP or Hostname",
        "TIP_SYNC_IP_B" => "Local or virtual VPN address (e.g. 100.x.x.x on Tailscale).",
        "TIP_SYNC_PORT_T" => "Hub TCP Port",
        "TIP_SYNC_PORT_B" => "WebSocket port for Direct Mode (default: 38472).",
        "TIP_SYNC_APPLY_T" => "Connect / Apply Changes",
        "TIP_SYNC_APPLY_B" => "Saves edited fields and reconnects the Sync session.",
        "TIP_SYNC_CLM_T" => "Claim Host Role",
        "TIP_SYNC_CLM_B" => "Transfers authoritative broadcasting to your PC without disconnecting the room.",
        "TIP_SYNC_REL_T" => "Release Host Role",
        "TIP_SYNC_REL_B" => "Releases the Host lease so another hunter can take over in the same room.",
        "TIP_SYNC_DISC_T" => "Disconnect Sync",
        "TIP_SYNC_DISC_B" => "Closes the network connection and switches immediately back to local mode.",
        "TIP_SYNC_OPT_AUTO_T" => "Auto-Host When Leading",
        "TIP_SYNC_OPT_AUTO_B" => "Automatically claims Host when your hunter is Slot 0 (party/quest leader).",
        "TIP_SYNC_OPT_MON_T" => "Receive Host Monsters",
        "TIP_SYNC_OPT_MON_B" => "Uses authoritative HP, capture, enrage, parts, and ailments from the Host (preserving your filters & language).",
        "TIP_SYNC_OPT_DMG_T" => "Receive Host Damage / DPS",
        "TIP_SYNC_OPT_DMG_B" => "Syncs party damage and combat timer from the Host (your own row stays highlighted locally).",
        "TIP_SYNC_OPT_DTH_T" => "Receive Death Counter",
        "TIP_SYNC_OPT_DTH_B" => "Shows the quest cart/death counter synchronized from the Host.",
        "TIP_SYNC_OPT_BDG_T" => "HOST / SYNC Overlay Badge",
        "TIP_SYNC_OPT_BDG_B" => "Draws a compact HOST, SYNC, or LOCAL pill in the corner of your widgets.",
        "TIP_SYNC_SIMPLE_AUTO_T" => "Automatic Sync",
        "TIP_SYNC_SIMPLE_AUTO_B" => "Stays disconnected solo and automatically pairs your party whenever 2+ hunters hunt together.",
        "TIP_SYNC_ADVANCED_T" => "Advanced Room / Sync Options",
        "TIP_SYNC_ADVANCED_B" => "Shows manual room codes, relay URL, masked token, and manual Host controls.",
        "TIP_SYNC_SIMPLE_T" => "Back to Simple View",
        "TIP_SYNC_SIMPLE_B" => "Returns to the clean 1-click Plug & Play view.",
        // --- Auto Updates (EN-US) ---
        "SETTINGS_SEC_UPDATES" => "Automatic Updates",
        "SETTINGS_UPD_AUTO" => "Check & auto-update while game is closed",
        "SETTINGS_UPD_MAPS" => "Auto-download .map files for new patches",
        "SETTINGS_UPD_IDLE" => "Current version: v{0}",
        "SETTINGS_UPD_CHECKING" => "Checking for updates...",
        "SETTINGS_UPD_UPTODATE" => "✓ Up to date (v{0})",
        "SETTINGS_UPD_DOWNLOADING" => "Downloading v{0} ({1}%)",
        "SETTINGS_UPD_READY" => "Ready v{0} (applies on exit)",
        "SETTINGS_UPD_MANUAL" => "Available v{0} (manual install)",
        "SETTINGS_UPD_APPLYING" => "Applying v{0}...",
        "SETTINGS_UPD_RESTARTING" => "Restarting to v{0}...",
        "SETTINGS_UPD_ERROR" => "Update check failed",
        "SETTINGS_UPD_BTN_CHECK" => "Check now",
        "SETTINGS_UPD_BTN_CHECKING" => "Checking...",
        "SETTINGS_UPD_BTN_APPLY" => "Update v{0}",
        "SETTINGS_UPD_BTN_DOWNLOAD" => "Download v{0}",
        "TRAY_UPD_CHECK" => "Check for Updates",
        "TRAY_UPD_CHECKING" => "Checking for updates...",
        "TRAY_UPD_DOWNLOADING" => "Downloading v{0} ({1}%)...",
        "TRAY_UPD_APPLY" => "Apply Update v{0} & Restart",
        "TRAY_UPD_MANUAL" => "Download Update v{0}",
        "TRAY_UPD_SHORT" => "Update v{0}",
        "UPD_BALLOON_READY_TITLE" => "Update Ready",
        "UPD_BALLOON_READY_BODY" => "HunterPie.Lite v{0} is ready. It will apply when the game/app closes or from the tray menu.",
        "UPD_BALLOON_MANUAL_BODY" => "HunterPie.Lite v{0} is available. Protected folder: download it from the tray menu.",
        "UPD_BALLOON_UPDATED_BODY" => "Successfully updated to HunterPie.Lite v{0}.",
        "UPD_BALLOON_UPTODATE_BODY" => "You are on the latest version (v{0}).",
        "UPD_BALLOON_ERROR_BODY" => "Update failed: {0}",
        "UPD_BALLOON_MAP_BODY" => "Address map for v{0} downloaded automatically. Attaching...",
        "TIP_UPD_AUTO_T" => "Automatic Updates (Plug & Play)",
        "TIP_UPD_AUTO_B" => "Checks GitHub Releases on launch. Silently updates & restarts when MH Wilds is closed; notifies the tray and applies on exit while playing.",
        "TIP_UPD_MAPS_T" => "Auto-Download .map Files",
        "TIP_UPD_MAPS_B" => "Automatically downloads and validates the updated MH Wilds .map file from GitHub after a new game patch.",
        "TIP_UPD_ACT_T" => "Check or Apply Update",
        "TIP_UPD_ACT_B" => "Checks GitHub Releases right now or immediately applies a downloaded update.",
        _ => key
    };

    private LocalizationData ResolveUncached(string path)
    {
        lock (_reloadLock)
        {
            XmlAttributeCollection? attributes = _document.SelectSingleNode(path)?.Attributes;

            if (attributes is null || attributes["String"]?.Value is not { } stringValue)
                return CreateDefault(path);

            return new LocalizationData(
                String: stringValue,
                Description: attributes["Description"]?.Value ?? path,
                Affixation: Enum.TryParse(attributes["Affixation"]?.Value, out Affixation afx) ? afx : Affixation.Prefix,
                Order: short.TryParse(attributes["Order"]?.Value, out short ord) ? ord : (short)0
            );
        }
    }

    private static LocalizationData CreateDefault(string path) => new(
        String: path,
        Description: path,
        Affixation: Affixation.Prefix,
        Order: 0
    );

    private static string NormalizeLanguageFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return "es-mx.xml";

        return fileName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
            ? fileName
            : fileName + ".xml";
    }

    private static XmlDocument LoadMergedDocument(string languageFileName, string languagesDir)
    {
        var baseDoc = new XmlDocument();
        string englishPath = Path.Combine(languagesDir, "en-us.xml");

        if (File.Exists(englishPath))
        {
            baseDoc.Load(englishPath);
        }
        else
        {
            baseDoc.LoadXml("<Strings/>");
        }

        // For Spanish LATAM (es-mx), first merge es-es as secondary fallback so missing LATAM entries stay in Spanish.
        if (languageFileName.Equals("es-mx.xml", StringComparison.OrdinalIgnoreCase))
        {
            string esEsPath = Path.Combine(languagesDir, "es-es.xml");
            if (File.Exists(esEsPath))
                MergeXmlFast(esEsPath, baseDoc);
        }

        if (!languageFileName.Equals("en-us.xml", StringComparison.OrdinalIgnoreCase))
        {
            string selectedPath = Path.Combine(languagesDir, languageFileName);
            if (File.Exists(selectedPath))
                MergeXmlFast(selectedPath, baseDoc);
        }

        return baseDoc;
    }

    /// <summary>O(N) dictionary-based XML merge instead of O(N^2) nested XPath queries.</summary>
    private static void MergeXmlFast(string sourceXmlPath, XmlDocument targetDoc)
    {
        var sourceDoc = new XmlDocument();
        sourceDoc.Load(sourceXmlPath);

        XmlNodeList? targetNodes = targetDoc.DocumentElement?.SelectNodes("//*[@Id]");
        XmlNodeList? sourceNodes = sourceDoc.DocumentElement?.SelectNodes("//*[@Id]");
        if (targetNodes is null || sourceNodes is null)
            return;

        var targetIndex = new Dictionary<string, XmlNode>(targetNodes.Count, StringComparer.Ordinal);
        foreach (XmlNode node in targetNodes)
        {
            string key = BuildNodeKey(node);
            targetIndex[key] = node;
        }

        foreach (XmlNode src in sourceNodes)
        {
            string key = BuildNodeKey(src);
            if (!targetIndex.TryGetValue(key, out XmlNode? dst) || src.Attributes is null || dst.Attributes is null)
                continue;

            if (src.Attributes["String"]?.Value is { } s && dst.Attributes["String"] is { } dstS)
                dstS.Value = s;

            if (src.Attributes["Description"]?.Value is { } d && dst.Attributes["Description"] is { } dstD)
                dstD.Value = d;

            if (src.Attributes["Affixation"]?.Value is { } afx)
            {
                XmlAttribute attr = dst.Attributes["Affixation"] ?? targetDoc.CreateAttribute("Affixation");
                attr.Value = afx;
                dst.Attributes.Append(attr);
            }

            if (src.Attributes["Order"]?.Value is { } ord)
            {
                XmlAttribute attr = dst.Attributes["Order"] ?? targetDoc.CreateAttribute("Order");
                attr.Value = ord;
                dst.Attributes.Append(attr);
            }
        }
    }

    private static string BuildNodeKey(XmlNode node)
    {
        string id = node.Attributes?["Id"]?.Value ?? string.Empty;
        var parts = new Stack<string>();
        XmlNode? current = node;
        while (current is not null && current.NodeType == XmlNodeType.Element)
        {
            parts.Push(current.Name);
            current = current.ParentNode;
        }
        return $"{string.Join('/', parts)}#{id}";
    }

    private sealed class ScopedLocalizationRepository(
        string scopePath,
        ILocalizationRepository parent) : IScopedLocalizationRepository
    {
        public LocalizationData? TryFindBy(string id)
        {
            string fullPath = $"{scopePath}[@Id='{id}']";
            return parent.ExistsBy(fullPath) ? parent.FindBy(fullPath) : null;
        }

        public LocalizationData FindBy(string id) => parent.FindBy($"{scopePath}[@Id='{id}']");
        public bool ExistsBy(string id) => parent.ExistsBy($"{scopePath}[@Id='{id}']");
        public string FindStringBy(string id) => parent.FindStringBy($"{scopePath}[@Id='{id}']");
    }
}
