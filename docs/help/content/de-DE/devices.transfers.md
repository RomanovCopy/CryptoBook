# Dateien zwischen PC und Android übertragen

Für lokale Ordner und Geräte gelten die bekannten Kopier- und Verschiebebefehle. Mögliche Richtungen sind PC → Android, Android → PC, innerhalb eines Geräts und zwischen zwei Geräten.

## Vorbereitung

> Beginnen Sie mit **Kopieren** und behalten Sie die Quelle. Trennen oder Abbrechen garantiert keine Rücknahme aller bereits bearbeiteten Objekte eines Gerätestapels. Ein unvollständiges Ziel kann zurückbleiben.

Prüfen Sie freien Speicher und Rechte auf beiden Seiten. Zwischen Geräten kann zusätzlich temporärer PC-Speicher nötig sein.

## Vorgehen

1. Wählen Sie die Quelldateien im Dateimanager. Nutzen Sie **Kopieren**, wechseln Sie zum Zielordner und wählen Sie **Einfügen**.
2. Zum Verschieben nutzen Sie **Ausschneiden** und Einfügen oder den Verschiebebefehl mit Ordnerauswahl.
3. Prüfen Sie bei gleichen Namen Ersetzen, Überspringen, Beide behalten oder Abbrechen sorgfältig. Für wichtige Daten ist es zunächst sicherer, beide Dateien zu behalten.
4. Warten Sie auf das Ergebnis im Fortschrittsfenster. Zum Stoppen wählen Sie **Abbrechen** und warten auf den Abschluss.

![Namenskonflikt beim Kopieren in einen Geräteordner.](images/S29-a.png "Namenskonflikt beim Kopieren in einen Geräteordner.")

![Abbrechen einer Übertragung im tatsächlichen Fortschrittsfenster.](images/S29-b.png "Abbrechen einer Übertragung im tatsächlichen Fortschrittsfenster.")

## Ergebnis prüfen

Vor dem Ersetzen speichert CryptoBook eine temporäre Kopie und vergleicht Größe und SHA-256-Prüfsumme. Auf dem PC schützt das Wiederherstellungsjournal die bisherige Datei. Auf MTP-Geräten behält sie bis zur Prüfung der neuen Datei einen Sicherungsnamen mit der Endung **.bak**. Für beide Versionen muss Platz vorhanden sein.

Prüfen Sie nach einem Verbindungsabbruch die in der Meldung genannten Pfade. Geben Sie der Sicherung den ursprünglichen Namen zurück, wenn er frei ist. Ist er belegt, vergleichen Sie zuerst beide Versionen. Eine **.tmp**-Datei kann unvollständig sein.

Prüfen Sie nach dem Kopieren das Ziel und öffnen Sie eine Beispieldatei. Beim Verschieben zwischen Quellen/Geräten wird die Quelle erst nach Prüfung der Kopie gelöscht, einschließlich Ordnerinhalt und SHA-256 erreichbarer Datenströme. Dies garantiert keine Rücknahme des gesamten entfernten Stapels.

## Abbrechen und zurückkehren

Prüfen Sie nach Abbruch oder Verbindungsverlust beide Seiten. Verbinden Sie erneut und vergleichen Sie vor einem neuen Versuch; behalten Sie die einzige brauchbare Kopie.

## Bei Problemen

Beheben Sie Speicher-, Rechte- oder Verbindungsprobleme und wiederholen Sie nur nötige Elemente. Lokale Wiederherstellungsjournale und der Windows-Papierkorb gelten nicht automatisch für Android.

## Verwandte Themen

- [Dateien kopieren und verschieben](help:files.transfer)
- [Namenskonflikte lösen](help:files.conflicts)
- [Möglichkeiten und Grenzen von Geräten](help:devices.limits)
