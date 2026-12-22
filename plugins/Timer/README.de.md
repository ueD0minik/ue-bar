# Timer-Plugin für ue Bar

[English](README.md) · **Deutsch** · [zurück zu ue Bar](../../README.de.md)

Timer mit Voreinstellungen und Namen, eine Stoppuhr mit Runden und Pomodoro – in der Bar, in der
Schnellsuche (`t 10`) und in der Pill: Fährt die Bar aus, zeigt die Pill die Restzeit des nächsten
Timers. Eingeklappt ist nichts sichtbar (OLED). Das Plugin kommt mit der ue Bar (Plugin-ID
`timer`), ist standardmäßig an und braucht keine Einrichtung.

![Der Timer-Tab](images/timer-tab.png)

![Einstellungen des Timer-Plugins](images/timer-settings.png)

## Den Tab bekommen

Beim ersten Start bietet die ue Bar einen Tab **Timer** an. Bei einem bestehenden Layout:
**Einstellungen → Layout → Vorschlag eines Plugins hinzufügen → Timer**, oder einzelne Kacheln im
Bearbeiten-Modus (Suche nach „Timer“, „Stoppuhr“, „Pomodoro“).

## Kacheln

| Kachel | Zeigt / macht |
|---|---|
| Neuer Timer | Voreinstellungen (5/10/15/25/45 min – änderbar), eigene Dauer mit −/+, Start; Tippen = erste Voreinstellung |
| Laufende Timer | Zeit des gewählten Timers und wann er endet; bei mehreren Timern eine Auswahl; Pause/Fortsetzen (Tippen), +1 min, Stopp |
| Stoppuhr | Zeit, Start/Pause (Tippen), Runde, Zurücksetzen; die letzten Runden unter der Zeit |
| Pomodoro | Zeit der Phase, Phase und Runde, Start/Pause (Tippen), Überspringen, Beenden; „Heute erledigt“ |

Wert für die Statuszeile: **Nächster Timer** (Restzeit des Timers oder der Pomodoro-Phase, die
zuerst fällig ist).

## Schnellbefehle

In der Schnellsuche (Win+Alt+Leertaste) oder im Assist-Feld:

| Eingabe | Startet |
|---|---|
| `t 10` | einen 10-Minuten-Timer |
| `t 1:30` | 1 h 30 min |
| `t 90s`, `t 1h`, `t 2,5` | 90 Sekunden, 1 Stunde, 2,5 Minuten |
| `t 25 Lernen` | 25 Minuten mit dem Namen „Lernen“ |
| `pomo` / `pomo stop` | startet / beendet Pomodoro |

Wörter, die nur mit „t“ anfangen (z. B. „Toaster“), bleiben eine normale Suche.

## Wenn ein Timer abläuft

Eine Benachrichtigung fährt als Pill mit Ton aus und bleibt 60 s oder bis du sie schließt. Im
offenen Panel hat sie einen Knopf **+5 min** (startet denselben Timer noch einmal für 5 Minuten).
Einstellungen:

| Einstellung | Standard | Bedeutung |
|---|---|---|
| Ton | Windows-Alarm | Windows-Alarm, eigene Tondatei (.wav/.mp3) oder keiner |
| Lautstärke | 70 | nur für den Ton (0–100) |

Ein abgelaufener Timer ist eine **wichtige** Meldung: Standardmäßig kommt sie auch bei pausierter
Bar, bei „Nicht stören“ von Windows und über Vollbild-Apps – abschalten lässt sich das für alle
wichtigen Meldungen unter **Einstellungen → Benachrichtigungen → Wichtige Meldungen** (bis 1.3.1
waren das zwei Schalter des Timers; ein ausgeschalteter Wert wurde übernommen).

Pomodoro meldet jede Phase (Arbeiten, kurze Pause, lange Pause nach 4 Runden – alles änderbar;
Dezimalzahlen wie 0,5 = 30 s gehen, praktisch zum Ausprobieren).

## Neustart und Standby

Timer, Stoppuhr und Pomodoro werden mit ihren festen Endzeiten gespeichert. Beende die ue Bar mit
laufendem Timer und starte sie später: Er läuft weiter – oder, wenn er in der Zwischenzeit
abgelaufen ist, meldet die ue Bar das sofort („Abgelaufen um 14:32“). Genauso nach dem Standby.
Eine Pomodoro-Phase, die im Standby endete, startet die nächste Phase ab jetzt, statt verpasste
Phasen nachzuholen.

## Zusammenarbeit mit anderen Plugins (Modul-Bus)

Pomodoro kann beim Beginn einer Arbeitsphase oder Pause eine Aktion eines anderen Plugins
auslösen – zum Beispiel ein Home-Assistant-Skript, das das Licht dimmt. Plugins sehen sich
standardmäßig nicht; du gibst es pro Plugin frei:

1. **Einstellungen → Plugins → Timer → Darf nutzen:** die Aktionen des anderen Plugins einschalten.
2. Unter **Pomodoro: Aktion beim Arbeitsbeginn** (bzw. Pausenbeginn) die Aktion wählen und, falls
   sie welche braucht, ihre Argumente als JSON (die Beschreibung der Aktion sagt, was sie nimmt).
   Home Assistant zum Beispiel: Aktion `ha.call_service`, Argumente
   `{ "domain": "script", "service": "turn_on", "target": { "entity_id": "script.beispiel" } }`.

Schaltest du die Freigabe wieder aus, wird nichts mehr ausgelöst; der Timer fragt dann erneut nach
(ein Hinweis mit **Erlauben** unter Einstellungen → Plugins).

![Einstellungen → Plugins → ein Plugin → Darf nutzen](images/permissions.png)

Das Plugin veröffentlicht selbst (andere dürfen sie nur mit Freigabe nutzen):

| Art | ID | Inhalt |
|---|---|---|
| Aktion | `timer.start` | `{ "minutes" \| "seconds" \| "duration": "1:30", "name"? }` → `{ "id" }` |
| Aktion | `pomodoro.start` / `pomodoro.stop` | Pomodoro starten (bzw. fortsetzen) / beenden |
| Ereignis | `timer.finished` | `{ id, name, seconds, at }` (`id` seit 1.12.0) |
| Ereignis | `timer.removed` | `{ id }` – ein Timer wurde vor Ablauf gestoppt oder entfernt (1.12.0) |
| Ereignis | `pomodoro.phase_changed` | `{ phase: work/short_break/long_break/idle, round, completedToday }` |

## Werkzeuge für KI-Assistenten (ue Bar 1.11.0)

Ein Assistenten-Plugin (z. B. Claude) darf die laufenden Timer **lesen** und einen **starten** oder **stoppen** (fragt
vorher; ein gestarteter Timer lässt sich rückgängig machen). Einstellungen → Plugin des Assistenten → Werkzeuge.

**Geplante Aktionen (ue Bar 1.12.0):** Plant der Assistent etwas für später („in 5 Minuten meinen Monitor aus“), steht es
hier als Timer mit einem Namen wie „Monitor aus (Claude)“ und der Restzeit. **Abbrechen** in der Timer-Kachel verwirft die
Aktion. Diese Timer machen keinen eigenen Ton (die ue Bar meldet, was die Aktion getan hat) und werden nie gespeichert –
nach dem Beenden der ue Bar sind sie weg. **Pausierst** du den Timer, verschiebt sich die Aktion: Sie läuft, wenn der Timer
wirklich endet, egal wie lange er pausiert war. Bemerkt die ue Bar das Ende mehr als 5 Minuten zu spät (der PC war im
Standby), läuft die Aktion nicht mehr – du bekommst nur eine Meldung. Diese 5 Minuten zählen ab dem Ende des Timers, nicht
ab der ursprünglich geplanten Zeit.

## Ressourcen

Eingeklappt tickt nichts: Das Plugin wacht nur auf, wenn etwas fällig ist. Die sekündliche
Aktualisierung der Anzeige läuft nur, solange die Pill, das Panel mit einer Timer-Kachel oder die
Statuszeile sichtbar ist.

## Für Entwickler

Alle Zeit läuft über `TimeProvider`; die Tests (`plugins/Timer/tests`) laufen mit einer Fake-Uhr –
über Mitternacht, Standby-Sprünge, Neustart mit laufenden und abgelaufenen Timern, der
Schnellbefehl-Parser, Freigaben erteilt/verweigert/widerrufen.
