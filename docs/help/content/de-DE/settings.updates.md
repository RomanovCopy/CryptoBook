# Updates prüfen und installieren

Eine Prüfung findet neuere stabile Versionen; die Installation lädt separat ein Installationsprogramm und startet es. Speichern Sie vorher gewöhnliche und Markdown-Dokumente und kopieren Sie wichtige Dateien separat. Der KI-Chat wird zwischen Programmstarts nicht gespeichert.

## Version prüfen

1. Öffnen Sie **Einstellungen → Info** und suchen Sie **Aktualisierungen**; scrollen Sie bei Bedarf nach unten.
2. Wählen Sie **Nach Updates suchen** und warten Sie bei **Nach Updates suchen…** auf das Ergebnis.

![Updateprüfung in den Programmeinstellungen](images/S47-c.png "Diese Schaltfläche prüft zunächst; sie startet kein Installationsprogramm.")

Ohne neuere Version erscheint **Sie haben die neueste Version von CryptoBook.**. Eine Hintergrundprüfung erfolgt beim Start, wenn seit der vorherigen Prüfung mindestens 24 Stunden vergangen sind; es ist kein fortlaufender Zeitgeber. Die manuelle Prüfung umgeht dieses Intervall und eine zuvor übersprungene Version.

## Aktion wählen

![Benachrichtigung über eine neue Version mit drei Aktionen](images/S47-d.png "Die fiktive Version 99.0.0 dient als Beispiel und bezeichnet keine öffentliche Veröffentlichung.")

- **Später** blendet die aktuelle Meldung aus, ohne eine übersprungene Version zu speichern.
- **Version überspringen** speichert genau diese Nummer und unterdrückt sie bei Hintergrundprüfungen. Eine andere neue Version wird nicht blockiert.
- **Herunterladen und installieren** lädt das Installationsprogramm und prüft die Dateiadressen, SHA-256 und Authenticode. Das Installationsprogramm und die laufende CryptoBook-Version benötigen vertrauenswürdige Signaturen mit demselben Herausgeberschlüssel. Bei einer unsignierten Installation oder einem Schlüsselwechsel ist eine manuelle Installation über die Veröffentlichungsseite erforderlich. Nach der Prüfung startet der Installer mit erhöhten Rechten. Fehlt bei einer älteren Quelle das Installationsprogramm, kann der Befehl die Veröffentlichungsseite öffnen.

Das integrierte Update verwendet auch im portablen Betrieb ein Installationsprogramm. Für ZIP-Updates folgen Sie der Installationsanleitung. Downloads nutzen den temporären Windows-Ordner; Abbruch oder Fehler stoppen den Vorgang und entfernen die unvollständige `.download`-Datei. Nach dem Start des separaten Installationsprogramms erfolgt ein Abbruch in dessen Fenster. Starten Sie nach erfolgreicher Installation CryptoBook und prüfen Sie Version, Einstellungen und Dokumente.

## Wenn Prüfung oder Installation fehlschlagen

Prüfen Sie bei **Es konnte nicht nach Updates gesucht werden. Überprüfen Sie Ihre Internetverbindung und versuchen Sie es erneut.** den Internet-/GitHub-Zugriff und versuchen Sie es später erneut. Prüfen Sie bei Downloadfehlern TEMP-Speicher und Berechtigungen. Starten Sie eine Datei nach fehlgeschlagener Integritätsprüfung nicht manuell; laden Sie erneut aus vertrauenswürdiger Quelle. Eine UAC-Ablehnung installiert das Update nicht. Löschen Sie zur Fehlerbehebung weder Profil noch Dokumente.

- [Installation und portabler Betrieb](help:start.install)
- [Benutzerdaten](help:settings.data)
- [Dokumente speichern](help:doc.save)
- [Häufige Probleme](help:settings.troubleshoot)
