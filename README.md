# Factognose

[**FactorioMonitor.exe für Windows x64 herunterladen**](https://github.com/Dreepa/factognose/releases/latest/download/FactorioMonitor.exe)

Die einzelne EXE in einen beschreibbaren Ordner legen und per Doppelklick starten. Windows 10 oder 11 mit .NET Framework 4.8 wird vorausgesetzt. Für die Windows-Netzwerkereignisse fragt der Monitor nach Administratorrechten. Die Messung läuft sofort, auch ohne gemeinsame Sitzung. Zum Beenden das Fenster schließen.

## Zwei PCs vergleichen

1. Beide Spieler starten den Monitor. Auf dem Auswertungs-PC **PC verbinden → Als Master starten → Kopieren** wählen. Nur dem Mitspieler den privaten Einladungscode schicken. Die Masterrolle ist unabhängig davon, wer Factorio hostet.
2. Auf dem zweiten PC unter **PC verbinden** den Code einfügen und **Beitreten und freigeben** wählen. Die Übertragung startet erst nach diesem Schritt. Die erste gemeinsame Datenzeile erscheint nach einigen Sekunden.
3. Im Spiel bei einem Hänger **Strg+Umschalt+F8** drücken oder im Monitor markieren. Nach der letzten Markierung beide Programme noch mindestens 12 Sekunden offen lassen. Unter **Sitzung verwalten → Trennen** lässt sich der Austausch jederzeit stoppen.
4. Über **Messordner** auf dem Master die Dateien `Vergleich-*.txt` und `Vergleich-*.csv` öffnen. Die Textdatei entsteht bei der ersten ausgewerteten Markierung. Pro Halbsekunde enthält die CSV die Werte beider PCs. Die Textdatei vergleicht die längsten Abstände in beiden Richtungen im Fenster von vier Sekunden davor bis zwei Sekunden danach.

## Daten und Grenzen

- Der eingeladene PC überträgt die Messwerte seit seiner Freigabe. Dazu gehören UTC-Zeiten, Spielrolle, UDP-Quelle, Anzahlen und Abstände, Kontrollpings, CPU-Last, Fehlerzähler, Heartbeat-Warnungen und Markierungen. Der Master sendet Abgleichzeiten und Empfangsbestätigungen. Es gibt keine Fernsteuerung.
- Die Programme verschlüsseln die Daten vor dem Versand mit einem zufälligen Sitzungsschlüssel aus dem Code. Der Cloudflare-Worker vermittelt eine WebSocket-Verbindung ohne Datenbank. Als Netzbetreiber verarbeitet Cloudflare Verbindungsmetadaten wie IP-Adressen. Der Code ist der Zugang zur Sitzung. Für jeden neuen Lauf einen neuen Code erzeugen.
- Auf beiden PCs bleiben lokale Dateien unter `%LOCALAPPDATA%\FactorioMonitor\Messungen`. Es werden keine Pakete im Rohformat, Steam-IDs oder Rohlogs übertragen. GitHub erhält die üblichen Updateanfragen. Kontrollpings gehen an das Gateway sowie 1.1.1.1 und 8.8.8.8.
- Die CSV kodiert die Rolle mit 1 für Client und 2 für Host, die Quelle mit 1 für Factorio und 2 für Steam. 0 steht jeweils für unbekannt. Steam kann weiteren Verkehr enthalten. Bei gemischten Spielern entscheidet die zuletzt erkannte Beitrittsanfrage. Ein großer Abstand allein belegt keinen Paketverlust.
- Der Master schätzt den Uhrversatz über den Nachrichtenaustausch. Er ordnet die nächste lokale Halbsekunde zu. `abgleich_rtt_ms` beschreibt die Abgleichverbindung, keine Spiellatenz. Bei einer Abweichung der Systemuhren über fünf Minuten bitte die Windows-Uhren synchronisieren. Bei kurzen Ausfällen wird automatisch neu verbunden. Nach etwa drei Minuten können Lücken bleiben. Die letzten Sekunden vor dem Schließen sind nur lokal verfügbar.

## Updates und Entwicklung

Bei jedem normalen Start prüft die EXE das aktuelle [GitHub-Release](https://github.com/Dreepa/factognose/releases/latest) vor der Windows-Rechteabfrage. Nur neuere Versionen mit passender RSA-Signatur über Versionsnummer und SHA-256-Prüfsumme werden installiert. Die alte EXE bleibt als versionsbezogene `.vorher`-Datei erhalten. Bei einem Fehler läuft die bisherige Version weiter. Die Signatur gilt für den Updater. Windows kann beim ersten Start einen unbekannten Herausgeber anzeigen. Kein Git oder GitHub-Konto auf den Spielrechnern erforderlich.

Für den Build mit PowerShell 7 und installiertem .NET SDK `pwsh -NoProfile -File .\Build.ps1 -Test` verwenden. Die Ausgabe liegt in `dist`. Der Vermittlungsdienst steht unter `relay`.

Für eine neue Ausgabe auf dem Signierrechner die vierteilige Version in `src/Updates.cs` und `src/app.manifest` erhöhen und `pwsh -NoProfile -File .\Prepare-Release.ps1` ausführen. Die geprüften Dateien in `release` zusammen mit den Quellen committen. Beim Push der neuen signierten update.txt auf main veröffentlicht GitHub Actions das Release und legt den zugehörigen Git-Tag an. Der private Schlüssel bleibt im Windows-Schlüsselspeicher des Signierrechners. Vor einem Rechnerwechsel eine neue Vertrauensbasis über ein mit dem bisherigen Schlüssel signiertes Update verteilen.
