using HunterPie.Core.Client;
using HunterPie.Core.Client.Localization;
using HunterPie.Core.Client.Localization.Entity;
using HunterPie.Core.Game.Enums;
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
    private string _currentLanguage;

    public string CurrentLanguage => _currentLanguage;

    public bool IsSpanish => _currentLanguage.StartsWith("es-", StringComparison.OrdinalIgnoreCase);

    public LiteLocalizationRepository(string languageFileName, string? languagesDir = null)
    {
        _languagesDir = languagesDir ?? ClientInfo.LanguagesPath;
        _currentLanguage = NormalizeLanguageFileName(languageFileName);
        _document = LoadMergedDocument(_currentLanguage, _languagesDir);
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
        "SETTINGS_SHOW_DPS" => "Mostrar DPS/s",
        "SETTINGS_SHOW_PCT" => "Mostrar porcentaje (%)",
        "SETTINGS_SHOW_NPCS" => "Mostrar NPCs / acompañantes",
        "SETTINGS_ONLY_COMBAT" => "Mostrar solo durante combate",
        "SETTINGS_SEC_BEHAVIOR" => "Comportamiento",
        "SETTINGS_SEC_PERF" => "Rendimiento e Idioma",
        "SETTINGS_MONSTER_WIDGET" => "Monstruos (Vida / Partes / Estados)",
        "SETTINGS_DAMAGE_WIDGET" => "Medidor de Daño / DPS",
        "SETTINGS_POLLING_SHORT" => "Escaneo",
        "SETTINGS_FPS_SHORT" => "FPS máx. overlay",
        "SETTINGS_RESET_BTN" => "Restablecer pos.",
        "SETTINGS_CONFIG_BTN" => "Abrir JSON",
        "SETTINGS_LOG_BTN" => "Abrir log",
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
        "TRAY_SHOW_OVERLAY" => "Mostrar Overlay (F9)",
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
        "TIP_ASTY_SMART_B" => "Muestra golpes restantes («Faltan N») en Parry, Choque y Montar, segundos activos al dispararse y porcentaje en el resto.",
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
        "SETTINGS_SHOW_DPS" => "Show DPS/s",
        "SETTINGS_SHOW_PCT" => "Show Percentage (%)",
        "SETTINGS_SHOW_NPCS" => "Show NPCs / Companions",
        "SETTINGS_ONLY_COMBAT" => "Show Only During Combat",
        "SETTINGS_SEC_BEHAVIOR" => "Behavior",
        "SETTINGS_SEC_PERF" => "Performance & Language",
        "SETTINGS_MONSTER_WIDGET" => "Monsters (HP / Parts / Ailments)",
        "SETTINGS_DAMAGE_WIDGET" => "Damage / DPS Meter",
        "SETTINGS_POLLING_SHORT" => "Scan Rate",
        "SETTINGS_FPS_SHORT" => "Max Overlay FPS",
        "SETTINGS_RESET_BTN" => "Reset Layout",
        "SETTINGS_CONFIG_BTN" => "Open JSON",
        "SETTINGS_LOG_BTN" => "Open Log",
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
        "TRAY_SHOW_OVERLAY" => "Show Overlay (F9)",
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
        "TIP_ASTY_SMART_B" => "Shows remaining hits («N left») for Parry, Power Clash & Mount, active timer seconds, and % for other statuses.",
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
