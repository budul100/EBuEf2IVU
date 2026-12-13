# EBuEf2IVU: Datenbankzugriffe des Adapters

Stand: 02.12.2026, Grundlage ist der aktuelle Quellcode (EF Core gegen MySQL/MariaDB).

## Zusammenfassung

* **Lesezugriff:** 11 Tabellen
* **Schreibzugriff:** 2 Tabellen
  * `fahrplan_sessionfahrplan`: UPDATE auf 3 Spalten
  * `fahrplan_sessioncrewing`: komplettes DELETE und INSERT
* **Verbindung:** per Umgebungsvariablen `MYSQL_STD_HOST`, `MYSQL_STD_DBNAME`, `MYSQL_STD_USER` und `MYSQL_STD_PASSWORD`. Alternativ steht ein Connection String in den Settings.
* **Server-Version:** wird beim ersten Verbinden per `ServerVersion.AutoDetect` ermittelt.
* **Keine Fremdschlüssel in der DB nötig:** Joins laufen nur über EF-Navigationen.

## Tabellen und Spalten

| Tabelle | Zugriff | Spalten |
|---|---|---|
| `fahrplan_session` | Lesen | `id`, `status`, `fahrplan_id`, `sim_ivutag`, `name`, `sessionkey`, `real_startzeit`, `sim_startzeit`, `sim_wochentag`, `timeshift` |
| `fahrplan_sessionfahrplan` | Lesen und Schreiben | Lesen: `id`, `zug_id`, `betriebsstelle`, `sortierzeit`, `bemerkungen`, `ist_Durchfahrt`, `gleis_plan`, `gleis_soll`, `gleis_ist`, `abfahrt_plan`/`_soll`/`_prognose`/`_ist`, `ankunft_plan`/`_soll`/`_prognose`/`_ist`. **Schreiben (UPDATE):** `gleis_ist`, `abfahrt_ist`, `ankunft_ist` |
| `fahrplan_sessionzuege` | Lesen | `id`, `zugnummer`, `bemerkungen`, `verkehrstage_bin`, `zuggattung_id` |
| `fahrplan_sessioncrewing` | Lesen und Schreiben | Lesen: alle Zeilen, nur zum Löschen. **Schreiben (DELETE, INSERT):** `betriebsstelle_anfang`, `betriebsstelle_ende`, `dienst`, `personalnachname`, `personalnummer`, `vorgaenger_zug_id`, `zug_id`. `id` wird von der DB vergeben. |
| `fahrplan_ffz` | Lesen | `id`, `zug_id`, `betriebsstelle`, `sortierzeit`, `bemerkungen`, `ist_Durchfahrt`, `gleis_plan`, `abfahrt_plan`, `ankunft_plan` |
| `fahrplan_zuege` | Lesen | `id`, `zugnummer`, `bemerkungen`, `verkehrstage_bin`, `zuggattung_id`, `fahrplanversion_id` |
| `zuege_zuggattungen` | Lesen | `id`, `zuggattung`, `bezeichnung`, `fzs`, `verkehrsart` |
| `fahrplanpunkt` | Lesen | `id`, `art`, `kuerzel`, `name` |
| `fahrplan_grundaufstellung` | Lesen | `gbt_id`, `fahrzeug_adresse`, `zugnummer` |
| `zn_feld` | Lesen | `id`, `fahrplanpunkt`, `gleis`, `kurzbezeichnung` |
| `gbt_fma` | Lesen | `gbt_id`, `fma_id` |
| `fma` | Lesen | `fma_id`, `decoder_adresse`, `timestamp` |

## Was der Adapter fachlich macht

| Funktion | Worker | Auslöser | Tabellen | Logik |
|---|---|---|---|---|
| Session ermitteln | alle Worker | beim Start und bei jedem Statuswechsel auf Vorbereitung oder Läuft | `fahrplan_session` | `id <> 0` und `status` in (1, 2, 5). Priorität: Läuft, dann Pausiert, dann Vorbereitung. Ergebnis ist genau eine Session. |
| Trassen initial importieren | Path | bei Vorbereitung oder Läuft, einmal pro Session | `fahrplan_ffz`, `fahrplan_zuege`, `zuege_zuggattungen` | Filter `fahrplanversion_id = session.fahrplan_id` und Verkehrstag. Der Verkehrstag ergibt sich aus `verkehrstage_bin` an der Wochentagsposition. Die Position wird aus `sim_wochentag` abgeleitet. |
| Netzpunkt-Whitelist | Path | einmal beim Start | `fahrplanpunkt` | `kuerzel` WHERE `art` IN (Setting `LocationTypes`) |
| Grundaufstellung senden | Vehicle | bei Vorbereitung oder Läuft, einmal pro Session | `fahrplan_grundaufstellung`, `zn_feld`, `gbt_fma`, `fma` | Genutzt werden `fahrzeug_adresse`, `zugnummer`, `betriebsstelle` und `gleis`. |
| Ist-Zeiten zurückschreiben | Vehicle | bei jeder Echtzeit-Nachricht ohne Prognose | `fahrplan_sessionfahrplan`, `fahrplan_sessionzuege` | Sucht den ersten Halt mit `betriebsstelle = X` und `zugnummer = Y`. Schreibt dann `gleis_ist` und `abfahrt_ist` (Von) bzw. `ankunft_ist` (Nach). |
| Crew-Abfrage | Crew | zyklisch bei laufender Session | `fahrplan_sessionfahrplan`, `fahrplan_sessionzuege`, `zuege_zuggattungen` | Halte mit `COALESCE(abfahrt_ist, abfahrt_soll, abfahrt_plan)` im Zeitfenster Simzeit ± Setting. Simzeit ist jetzt plus `timeshift`. Der Mitternachtsübergang wird berücksichtigt. |
| Crew schreiben | Crew | nach IVU-Antwort | `fahrplan_sessionzuege`, `fahrplan_sessioncrewing` | Zugnummer wird auf `zug_id` abgebildet (bei Duplikaten die kleinste ID). Danach werden alle Crewing-Zeilen gelöscht und neu eingefügt, in einer Transaktion. |

## Annahmen, die bei Änderungen an der Session-Steuerung kritisch sind

1. **Statuscodes:** 1 = Vorbereitung, 2 = Läuft, 3 = Beendet, 5 = Pausiert. Code 3 wird nie abgefragt, "Beendet" ergibt sich nur aus einem MQTT/Multicast-Statustelegramm. Wird ein neuer Status eingeführt, ignoriert ihn der Adapter.
2. **Eine einzige aktive Session:** Bei mehreren Sessions mit Status 1, 2 oder 5 gewinnt Läuft vor Pausiert. Bei Gleichstand ist die Auswahl nicht deterministisch (kein Sekundärkriterium). Die Zeile `id = 0` wird als Default-Session ausgeschlossen.
3. **Keine Session-ID in den Session-Tabellen:** Die Tabellen `fahrplan_sessionfahrplan`, `fahrplan_sessionzuege` und `fahrplan_sessioncrewing` werden ohne Session-Filter gelesen und geschrieben. Der Adapter setzt voraus, dass sie ausschließlich die aktuelle Session enthalten. Bei parallelen Sessions oder einer Session-Historie in diesen Tabellen würden falsche Halte beschrieben und die Crewing-Daten komplett überschrieben.
4. **Spaltenformate in `fahrplan_session`:**
   * `real_startzeit` und `sim_startzeit` sind Unix-Timestamps (int) und werden in Lokalzeit umgerechnet, genutzt wird nur die Uhrzeit.
   * `timeshift` ist ein int in Sekunden.
   * `sim_ivutag` ist ein Datum. Bei NULL fällt der Adapter auf "heute" zurück.
   * `sim_wochentag` ist eine Bitmaske als String. Die Position des ersten Zeichens `'1'` ergibt den Wochentag, Index 0 = Montag.
   * `sessionkey` wird als Schlüssel beim Trassenimport an IVU verwendet.
5. **Format `verkehrstage_bin`:** 7 Zeichen, Position 0 = Montag, `'1'` = verkehrt. Das Zeichen wird im Speicher geprüft, im SQL nur die Länge.
6. **Zeitspalten:** `abfahrt_*`, `ankunft_*` und `sortierzeit` sind TIME-Spalten (TimeSpan) ohne Datum.
7. **Spalte `ist_Durchfahrt`:** wird als Boolean ohne spezielle MySQL-Typzuordnung gelesen (tinyint).
8. **Spalte `gleis_ist`:** Von und Nach schreiben in dieselbe Spalte. Haben beide Legs denselben Halt, überschreibt der später verarbeitete Wert den anderen.
9. **Halt-Zuordnung beim Schreiben:** Die Zuordnung erfolgt nur über Betriebsstelle und Zugnummer, ohne Sortierung. Bei mehrfach bedienter Betriebsstelle trifft es einen beliebigen Halt.
10. **Rechte:** Das DB-Konto braucht SELECT auf alle Tabellen, UPDATE auf `fahrplan_sessionfahrplan` und DELETE sowie INSERT auf `fahrplan_sessioncrewing`.

## Weitere Infos

* **Status per MQTT/Multicast:** Der laufende Status kommt per Telegramm. Die DB wird beim Start und bei jedem Statuswechsel gelesen, nicht gepollt. Ändert sich die Session in der DB ohne Telegramm, merkt der Adapter es nicht.
* **Ungenutzte Joins:** Die Tabellen `gbt_fma` und `fma` werden mitgeladen, aber fachlich nicht verwendet. Die Fahrzeugadresse stammt aus `fahrplan_grundaufstellung.fahrzeug_adresse`. Die Spalten `fma.decoder_adresse` und `fma.timestamp` wären also entbehrlich. Die Tabellen müssen aber existieren, solange der Join im Code steht.
* **Ungenutzte Spalten:** `gleis_soll` und `ankunft_ist` werden mitgelesen, aber nicht ausgewertet. `fahrplan_session.name` wird nur fürs Logging genutzt.
* **Ungenutzte Methoden:** Im Connector sind `GetEBuEfSessionActiveAsync` (Status = 2), `GetTrainRunsDispoAsync(trainId)` und `GetTrainTypeIdAsync` vorhanden, werden von den Workern aber nicht aufgerufen.
* **Wiederholungsversuche:** Bei DB-Fehlern wiederholt der Adapter je nach Setting `RetryTime` endlos im Intervall oder gar nicht.
