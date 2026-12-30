# Tok baterie 2.0.0 – rozsáhlý náhled

## Změny
- Přehled zachovává původní důležité hodnoty; graf, historie, baterie, systém a události jsou oddělené.
- Adaptivní interval, měření na pozadí, vynechání vykreslování skrytých záložek, aktualizace buněk pouze při změně, lokální diagnostika při chybě.
- Nativní DPI opt-in .NET Framework 4.8 (PerMonitorV2), základní souřadnice 96 DPI, vyšší řádky přehledu. Vyžaduje ověření na fyzickém displeji.
- Časově vážené průměry, scénáře výdrže z pozorovaných výkonů, lineární odhad v zadaný čas, tempo %/h. Nabíjení zachovává původní naučený profil.
- Minutová historie s integrací Wh pouze z naměřených sousedních vzorků bez výpadku; denní agregace po 30 dnech, čištění po 365 dnech. Lokální soubory bez databázové závislosti.
- Přehled energie, doby měření, výdrže, kapacity, stav nabití, odhad ekvivalentních cyklů; CSV. Staré údaje nejsou zpětně dopočítávány.
- Diagnostika WMI je na vyžádání, dostupnost se liší podle hardwaru; odečet GPU engine není příkon GPU.
- Motiv, kompaktní okno, připnutí nad ostatní, nastavení ikony (výkon, průměr, procenta, zbývající čas, střídání), poloha okna, autostart, export/import XML, ruční kontrola verze.
- Rozšířená upozornění na vysoký odběr, nízký čas výdrže, adaptér, stojící nabíjení, vybíjení na adaptéru a výraznou změnu kapacity.

## Výsledek sestavení a ověření
- Windows build a self-test: úspěch. GitHub Actions run 52660920655, commit d0a565ff5089cec39de2ec84e25f8263b7e7b11f.
- Čtyři náhledy GUI byly vygenerovány: přehled pro nabíjení a vybíjení, graf, nastavení. Na standardním měřítku jsou přehled a kontrolované záložky čitelné.
- Přiložený binární soubor pochází z tohoto sestavení. EXE a .config patří k sobě.

## Omezení
- Výkon baterie není příkon ze zásuvky. Senzory CPU/GPU, proud, teplota, napětí a cykly mohou být nedostupné; nejsou nahrazovány domněnkami.
- Model výdrže je scénář, nikoli garantovaný interval. Kapacita hlášená firmwarem může kolísat. Ekvivalentní cykly jsou odhad z monitorované energie.
- Minutové souhrny nejsou syrová sekundová měření; po výpadku nebo ukončení není spotřeba rekonstruována.
- Historie, fyzické DPI, čitelnost tmavého režimu a výkon programu vyžadují praktické ověření na Windows 11; self-test není náhradou.
- V hlavní větvi zůstává stabilní 1.2.1 do praktického ověření nové verze; nová portable verze je ve větvi v2-preview.
