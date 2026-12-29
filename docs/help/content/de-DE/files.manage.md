# Öffnen, umbenennen und löschen

Ein Befehl verwendet die ausgewählte Zeile. Bewahren Sie vor Änderungen wichtiger Dateien eine separate Kopie auf. Vor dem lokalen Löschen prüft die App den freien Papierkorbplatz und bittet um Bestätigung der Löschart.

## Öffnen oder Pfad kopieren

Ein Doppelklick öffnet einen Ordner. Wählen Sie für eine Datei **Öffnen**: Unterstützte Dokumente öffnen sich in CryptoBook, andere vorgesehene Aktionen können eine externe Anwendung nutzen. **Öffnen mit** ruft für eine lokale Datei die Windows-Programmauswahl auf. Bei einem lokalen Ordner zeigt das Untermenü **Öffnen mit** Programme an, die in Windows zum Öffnen von Ordnern registriert sind. **Im Datei-Explorer anzeigen** zeigt ein lokales Objekt im Windows-Datei-Explorer. Diese Aktionen benötigen ein geeignetes lokales Objekt und Windows-Unterstützung.

**Pfad kopieren** kopiert ausgewählte Pfade zeilenweise in die Windows-Zwischenablage, keine Dateiinhalte. Prüfen Sie Auswahl sowie lokale oder Geräteadresse, bevor Sie den Text weiterverwenden.

## Ein Objekt umbenennen

1. Wählen Sie genau eine Datei oder einen Ordner und **Umbenennen**.
2. Bearbeiten Sie den Namen in der Zeile. Ohne neue Erweiterung bleibt die bisherige automatisch erhalten. Eine ausdrücklich eingegebene Erweiterung ersetzt die alte. Zum gezielten Entfernen verwenden Sie das Mehrfach-Umbenennen mit leerer Erweiterungsmaske.

![Schritt 2. Vollständigen neuen Dateinamen in der Zeile bearbeiten](images/S21-a.png "Schritt 2. Vollständigen neuen Dateinamen in der Zeile bearbeiten")

3. Enter wendet die Änderung an. Esc fragt nach der Bestätigung zum Verwerfen der Bearbeitung; bestätigen Sie den Abbruch, um den alten Namen wiederherzustellen. Bei einem Fehler wird der bisherige Name mit einer Meldung wiederhergestellt.

Aktualisieren Sie anschließend die Liste und prüfen Sie den vollständigen Pfad. Einzelnes Umbenennen aktualisiert den passenden Pfad des aktiven Dokuments und angeheftete sowie zuletzt verwendete Verweise. Eine separate Warnung kann auf fehlgeschlagene Verweisaktualisierung hinweisen. Ordnerbäume und externe Verknüpfungen verfolgen Dokumente nicht allgemein. Für mindestens zwei lokale Dateien gibt es das Mehrfach-Umbenennen.

## Löschen

Wählen Sie lokale Objekte und dann **Löschen**. Kann der Windows-Papierkorb die gesamte Auswahl aufnehmen, bestätigen Sie das Verschieben. Ist der Papierkorb nicht verfügbar, reicht der Platz nicht aus oder lässt sich der freie Platz nicht ermitteln, bietet die App das endgültige Löschen **aller ausgewählten lokalen Objekte** an. Falls der Papierkorb während des Vorgangs keine weiteren Objekte annimmt, gilt eine neue Bestätigung nur für die übrigen Objekte. Bei Abbruch bleiben diese am ursprünglichen Speicherort. Bereits verschobene Objekte bleiben im Papierkorb.

Dateien und Ordner auf Wechseldatenträgern wie USB-Sticks und Speicherkarten werden nach der Bestätigung endgültig gelöscht.

Öffnen Sie zum Zurückholen den Windows-**Papierkorb**, markieren Sie die Objekte und wählen Sie **Wiederherstellen**. Sie kehren in ihre ursprünglichen Ordner zurück. Bei Abbruch eines laufenden Stapels oder einem Fehler können einige Objekte bereits im Papierkorb liegen, während andere unverändert bleiben. Bereits verschobene Objekte stellen Sie im Papierkorb wieder her. Nach dem Leeren des Papierkorbs oder endgültigem Löschen daraus entfällt diese normale Wiederherstellung.

Für Android und andere entfernte Quellen erscheint eine separate Warnung vor endgültigem Löschen. Bei gemischter Auswahl gelten für lokale Objekte die obigen Regeln und für entfernte Objekte die Regeln des jeweiligen Geräts.

## Unterbrochene Vorgänge wiederherstellen

Die Schaltfläche **Vorgänge wiederherstellen** ist nur verfügbar, wenn der geöffnete Ordner ein ausstehendes Wiederherstellungsprotokoll enthält. Während der Wiederherstellung und nach erfolgreichem Abschluss ist sie deaktiviert. Protokolle werden beim Ordnerwechsel, beim Aktualisieren und nach Dateioperationen geprüft. Öffnen Sie für eine unterbrochene Übertragung den Zielordner, für Mehrfach-Umbenennen den Ordner der ersten Quelldatei. Diese Schaltfläche stellt keine Objekte aus dem Windows-Papierkorb wieder her.

Wenn nach Abschluss eines Vorgangs temporäre Dateien gesperrt bleiben, geben Sie diese frei und wählen Sie **Vorgänge wiederherstellen**. Für diesen Vorgang wiederholt CryptoBook nur die Bereinigung. Verschobene und umbenannte Dateien behalten ihre neuen Pfade.

Wenn CryptoBook das Protokoll nicht lesen oder den gesicherten Dateien nicht zuordnen kann, meldet **Vorgänge wiederherstellen** das Problem und lässt den Ordner unverändert. Bewahren Sie die versteckten Ordner `.cryptobook-operation-*` auf. Schließen Sie die Wiederherstellung ab, bevor Sie zu einer älteren Version zurückkehren. Ältere Versionen können unterbrochene Vorgänge mit dem neuen Protokollformat nicht wiederherstellen.

Objekte, die eine frühere Version in einem benachbarten Wiederherstellungsordner aufbewahrt hat, lassen sich weiterhin über diese Schaltfläche im Ordner mit dem alten Protokoll zurückholen.

## Mit Archiven arbeiten

Wählen Sie lokale Dateien oder Ordner und anschließend **Archiv erstellen…** in der Symbolleiste oder im Kontextmenü. Wählen Sie Zielordner, einen neuen Archivnamen und ZIP oder 7z. Ein optionales Passwort aktiviert AES-256; ZIP-Passwörter dürfen 1–99 druckbare ASCII-Zeichen enthalten. Wählen Sie 7z für Unicode-Passwörter.

Für ein einzelnes ZIP, 7z, RAR oder RAR5 stehen **Archiv entpacken…** und **Archiv prüfen…** bereit. Beim Entpacken wird ein neuer Ordner erstellt; vorhandene Dateien und Ordner werden nicht ersetzt. Wählen Sie bei Konflikten einen neuen Namen. Das voreingestellte Entpacklimit beträgt 20 GiB und kann im Dialog geändert werden. Im Fortschrittsfenster lässt sich der Vorgang abbrechen. Bei Fehlern oder Abbruch wird kein Endergebnis erstellt; sind temporäre Dateien gesperrt, nennt die Meldung ihren Ordner.

Das Archivpasswort ist vom CryptoBook-Schlüssel getrennt, wird nicht gespeichert und beim Start aus dem Feld gelöscht. Geben Sie es nach einem Fehler erneut ein. Eine Integritätsprüfung ist keine Prüfung auf Schadsoftware. Android/MTP, Netzwerkpfade, RAR-Erstellung und Bearbeitung innerhalb von Archiven werden noch nicht unterstützt. Verknüpfungen und unsichere Namen werden abgelehnt.

Ein Doppelklick auf ZIP, 7z oder RAR öffnet es als Ordner im FileExplorer; alternativ wählen Sie **Archiv öffnen**. Im Baum erscheint dieser Ordner im Verzeichnis des Quellarchivs. Verlauf, Nach oben, Filter und Text-/Bildvorschau sind verfügbar. Geschützte Archive fragen nach dem Passwort. Der Titel zeigt den schreibgeschützten Modus an.

Zum Entpacken ausgewählter Inhalte wählen Sie **Kopieren**, wechseln in einen lokalen Ordner und wählen **Einfügen**. Lassen Sie das Quellfenster bis zum Abschluss geöffnet. Ein ausgewähltes Objekt ist auf 20 GiB begrenzt; wählen Sie bei Konflikten Beide behalten oder Überspringen. Ersetzen, Bearbeiten im Archiv, Alle Dateien und verschachtelte Archive sind nicht verfügbar. Die Vorschau schreibt keine entpackten Daten auf den Datenträger. Beim Schließen werden Passwort und Quellsperre freigegeben.

## Verwandte Themen

- [Mehrere Dateien umbenennen](help:files.batch)
- [Möglichkeiten und Grenzen der Quellen](help:devices.limits)
- [Zwei Editoren, Umbenennen und Schließen](help:doc.switch)
