# Tok baterie

## Oprava zobrazení ve verzi 1.2.1

Na snímku po přeinstalování Windows se text zvětšil, zatímco řádky přehledu měly menší výšku. Ukazatele nabití, výkonu a kapacit se proto ořezávaly.

Verze 1.2.1 počítá rozložení v souřadnicích odpovídajících 96 DPI a měřítko celého okna svěřuje Windows. Nastavení je součástí manifestu EXE. Staré volání, které při spuštění zapínalo vlastní škálování, je z cesty spuštění odebrané. [Microsoft Learn – měřítko plochy ve Windows](https://learn.microsoft.com/en-us/windows/win32/hidpi/high-dpi-desktop-application-development-on-windows)

Ověřena byla struktura EXE, nastavení manifestu, vstupní bod a úplnost ZIP. Vizuální zkouška ve Windows zůstává otevřená.

## Audit verze 1.2

Audit verze 1.1 a změny ve verzi 1.2. Kontrola zahrnovala zdrojový kód, výpočty, životní cyklus okna, práci s údaji Windows, ukládání a zobrazení grafu.

| Oblast | Zjištění ve verzi 1.1 | Změna ve verzi 1.2 |
|---|---|---|
| Hlavní panel | Tlačítko aplikace ukazovalo název a obecnou ikonu. Při zavření zůstala k dispozici ikona u hodin. | Titulek a náhled ukazují výkon v desetinách wattu. Náhled používá zelené kladné a červené záporné číslo. Tlačítko hlavního panelu používá číselný překryv nebo číselnou ikonu okna. Výchozí volba při zavření minimalizuje okno a zachová jeho tlačítko na panelu. |
| Oznamovací oblast | Ikona u hodin ukazovala stav baterie. Aktuální výkon byl v textu po najetí. | Ikona přímo zobrazuje podepsanou hodnotu výkonu. Text po najetí uvádí desetiny wattu a nabití. Číselné ikony se překreslují při změně zobrazené hodnoty. |
| Frekvence odečtu | Časovač, detekce mezer v grafu a okna výpočtů měly pevné časové parametry. | Interval 1 až 30 sekund lze nastavit za běhu. Podle intervalu se upraví detekce výpadků, průměrování, reakce na změnu výkonu a učení nabíjecích pásem. Windows mohou dodat podnět k odečtu při změně napájení nebo probuzení. |
| Přímo hlášená nula | Zpomalení nebo konec nabíjení mohly zanechat starší odvozený tok, i když aktuální hodnota z Windows byla 0 W. | Hlášená nula zůstává 0 W. Když výkon chybí, aplikace používá odhad jen při dostatečně nedávné změně energie. Odhad je označený v ikoně po najetí, v grafu i v CSV. |
| Údaj těsně u hranice | Zaokrouhlení mohlo vizuálně dosáhnout celého procenta ještě před skutečným dosažením hranice. | V blízkosti hranice aplikace zobrazí více desetinných míst nebo vztah k hranici. Například 79,999 % se zobrazí jako méně než 80 %. Stav dosažení se počítá z hodnoty před zaokrouhlením. |
| Historie výkonu | Graf měl pohled na 30 minut bez konkrétních hodnot u jednotlivých bodů a bez exportu. | Rozsah 5, 15, 30, 60 nebo 120 minut. Po najetí je vidět čas, výkon a procento nabití. Graf ukazuje minimum a maximum přímo měřeného výkonu. CSV obsahuje zvolený rozsah, energii, směr a původ hodnoty. Historie se sbírá od spuštění programu a drží se v paměti. |
| Naučený průběh nabíjení | Profil mohl před prvním zapsaným vzorkem nové baterie použít starší naměřené hodnoty. | Při významné změně konstrukční kapacity odhad starý profil vynechá už při výpočtu. Učení čistého profilu se spustí, jakmile přijdou použitelné vzorky. |
| Ukládání | Poškozený soubor nastavení mohl být přepsán automatickým uložením nových průměrů. | Při chybě načtení se použijí výchozí volby. Původní soubor zůstává k dispozici a při ruční změně nastavení vznikne záloha. CSV i nastavení se zapisují nejprve do pomocného souboru. |

## Ověření

- Živý odečet na Windows vrátil záporný tok při vybíjení, kapacity v Wh a kritickou hranici aktivního plánu.
- Testy pokryly změnu odběru při intervalu 2 s a 30 s, zachování skutečné nuly, hranice blízko 30 %, 80 % a 100 %, naučená pásma nabíjení, uložení nastavení a oddělení měření a odhadů v CSV.
- Kontrola rozhraní ověřila změnu intervalu za běhu, volbu rozsahu grafu, minimalizaci na hlavní panel, režim pouze u hodin, obnovení okna a úplné ukončení.
- Vykreslení náhledu bylo vyzkoušeno pro obě polarity. Výsledný vzhled připnutého tlačítka se řídí také nastavením Průzkumníka Windows. Při nedostupném číselném překryvu se aplikace pokusí načíst číselnou ikonu přímo do okna. Přesná hodnota je dostupná v titulku okna i v oznamovací oblasti.
- Testovací relace odmítla nativní překryv s kódem 0x80070005. Přímý test předání miniatury mimo požadavek Průzkumníka vrátil 0x80070057. Kontrola vzhledu konkrétního připnutého tlačítka vyžaduje běžnou relaci Průzkumníka na cílovém počítači.

## Podklady Windows

- Čtení výkonu a kapacity baterie. [Microsoft Learn – Get battery information](https://learn.microsoft.com/windows/apps/develop/devices-sensors/get-battery-info)
- Zobrazení číselného překryvu na hlavním panelu, včetně omezení pro malé ikony. [Microsoft Learn – SetOverlayIcon](https://learn.microsoft.com/windows/win32/api/shobjidl_core/nf-shobjidl_core-itaskbarlist3-setoverlayicon)
- Vlastní barevný náhled a přijímání požadavků z Windows. [Microsoft Learn – DwmSetIconicThumbnail](https://learn.microsoft.com/windows/win32/api/dwmapi/nf-dwmapi-dwmseticonicthumbnail)
