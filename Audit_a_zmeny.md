# Tok baterie 2.0.1 – opravná revize

- Dříve pouze ruční kontrola verze v main (kde zůstalo 1.2.1). Teď skutečná
  automatická kontrola dostupnosti nové verze, potvrzené stažení, validace SHA-256
  a verze, atomická výměna EXE/config a návrat při selhání výměny.
- Auto interval v otevřeném okně respektuje nastavení i při stojícím nabíjení,
  okamžitá reakce po obnovení okna, mini režim je živý. Nastavení zobrazuje
  skutečnou frekvenci. Ruční interval je vždy přesný.
- Chybný nebo dlouhý odečet nezobrazuje staré údaje jako nové, omezený opakovaný
  pokus po timeoutu, zneplatnění vzorků po uspání a probuzení.
- Validace sentinelů baterie, nulové kapacity, historie při chybě zápisu,
  rozdělení integrace mezi minuty, korektní časově vážený průměr na hranici okna.
- Historie při ukončení čeká na rozpracovaný zápis (max. 5 s).
- Zlepšené upozornění po přerušení měření, kompaktní okno bez falešné výdrže
  při stojícím nabíjení, bezpečnější import nastavení, přehlednější záložka aktualizací.
- Windows CI: původní výpočtové testy, regresní testy plánu měření, test validace
  ZIP a rollbacku při selhání konfigurace, živý časovač s řízenými údaji
  včetně chyby, minimalizace, obnovení, uspání/probuzení, přepnutí záložek,
  historie a nastavení; samostatné náhledy záložek.
- Testy simulovaných senzorů nenahrazují fyzický test konkrétního Dellu.
  SHA-256 z téhož HTTPS repozitáře chrání proti poškození souboru, není podpisem vydavatele.
