<p align="center"><img src="branding/png/thixbill-full.png" alt="ThixBill" width="420"></p>

# ThixBill

**Rechnungen, Angebote und Ausgaben – für Windows und macOS.** Die Desktop-Schwester von MatBill: Rechnungen im Dokument-Editor,
E-Rechnung nach ZUGFeRD und XRechnung, Storno, Zahlungen, Serien, Ausgaben mit Belegen – und das alles als **lesbare Dateien** statt
in einer Datenbank, die nur ein Computer lesen kann. Jede Rechnung ist eine JSON-Datei mit ihrem PDF daneben, sortiert nach Jahren
(`Rechnungen/2026/RE-2026-0001 Beispiel GmbH.pdf`). Eine Bibliothek kann ein Ordner auf diesem Computer sein, eine **Cloud-Bibliothek**,
die die ThixCloud auf allen Geräten gleich hält, eine Freigabe auf der **NAS** – dann sehen **mehrere Computer zugleich dieselbe Ablage** –
oder dein **MatBill**-Server.

![Übersicht](docs/images/main-overview-light.png)

## Was ThixBill kann

- **Bibliotheken** an vier Orten: ThixCloud (lokal arbeiten, auch offline, abgeglichen mit allen Geräten deines Kontos), Ordner,
  Netzwerkfreigabe (SMB, mit eigener Anmeldung) und MatBill (über dessen App-API; jeder Computer meldet sich im Browser an und wird dort freigegeben – kein Schlüssel zum Abtippen; „In MatBill öffnen“ in der Liste und im Formular öffnet MatBill im Browser, auf den Seiten von Rechnungen, Angeboten, Kunden, Artikeln, Ausgaben und Serien direkt den Eintrag in MatBill). Mehrere Bibliotheken,
  eine ist geöffnet (Wechsel in der Titelleiste).
- **Seitenleiste** wie in ThixPhoto: Übersicht, Rechnungen, Angebote, Serien, Ausgaben, Kunden, Artikel – und die **Ablage** als Baum
  der Jahre (2026 › Rechnungen, Angebote, Ausgaben), so wie die Ordner der Bibliothek.
- **Übersicht**: Umsatz, Offen, Überfällig, Ausgaben des Jahres, was zu tun ist (überfällige Rechnungen, Entwürfe, offene Angebote,
  Belege zum Prüfen, fällige Serien), Umsatz und Ausgaben je Monat, zuletzt ausgestellt.
- **Rechnungen und Angebote**: Entwurf mit Kunde oder freiem Empfänger, Positionen (aus Artikeln oder frei; Menge, Einheit, Preis,
  Steuersatz – die Summen rechnen live, Steuer einmal je Satz), Leistungsdatum oder -zeitraum, Zahlungsziel, Leitweg-ID, Texte mit
  Platzhaltern ({Days}, {DueDate}, {ValidUntil}), **Vorschau** genau so, wie das PDF wird (DIN 5008, Fensterumschlag).
- **Ausstellen** gibt die Nummer (Muster wie `RE-{YYYY}-{NNNN}`), das Datum und das PDF – eine Rechnung als **ZUGFeRD-E-Rechnung**
  (PDF/A-3 mit EN-16931-XML), auf Wunsch als **XRechnung**. Danach ist das Dokument fest: ein Fehler wird **storniert** (Stornorechnung
  mit eigener Nummer und negativen Beträgen).
- **Zahlungen** (auch Teilzahlungen) bis „bezahlt“, zurücknehmbar; Angebote **angenommen / abgelehnt** und mit einem Klick **in eine
  Rechnung übernommen**; **Duplizieren**, „Als versendet“, Verlauf jedes Dokuments (wer hat wann auf welchem Computer was getan).
- **Serien**: wöchentlich bis jährlich, jeder Termin vom ersten aus gezählt (31.01. → 28.02. → 31.03.), Leistungszeitraum, als Entwurf
  oder sofort ausgestellt. Solange ThixBill läuft, wird aus jedem fälligen Termin eine Rechnung – auf mehreren Computern **nie doppelt**.
- **Ausgaben** mit Belegen (PDF, Bild, XML …) neben der Ausgabe in der Bibliothek; ein Beleg ins Fenster ziehen legt eine Ausgabe an –
  eine **E-Rechnung des Lieferanten füllt alle Felder exakt**, ein anderes PDF wird so gut wie möglich gelesen und zum Prüfen markiert.
- **Kunden** (Firma/Person, Kundennummer aus dem Nummernkreis, USt-IdNr., Leitweg-ID, eigenes Zahlungsziel, ihre Dokumente) und
  **Artikel** (Leistungen und Produkte mit Preis und Steuersatz).
- **Firma**: Anschrift, Bank, Steuernummer, **Kleinunternehmer** (§ 19 UStG), Logo, Farbe, Gestaltung (Klassisch, Linien, Akzent) mit
  Musterrechnung, Nummernkreise mit Vorschau, Texte, Kategorien – in der Bibliothek (`Firma.json`), also auf jedem Computer gleich.
- **Export** für die Steuerberatung: ein Jahr als ZIP mit `Rechnungen.csv`, `Ausgaben.csv`, `Übersicht.csv` (Excel) und allen PDFs
  und Belegen.
- **Mehrere Computer, eine Ablage**: Nummern werden auf der Freigabe exklusiv vergeben (nie zweimal dieselbe), niemand sperrt etwas,
  und eine Änderung, die auf einem älteren Stand beruht, wird abgewiesen statt die eines anderen zu überschreiben. Änderungen der
  anderen erscheinen nach wenigen Sekunden.
- **ThixCloud** (MatCloud): dieselben Bibliotheken auf allen Geräten (nie Passwörter oder API-Schlüssel); eine Cloud-Bibliothek gleicht
  jede ihrer Dateien ab.
- **Desktop wie gewohnt**: ein normales Programm – Schließen beendet es; mit **Anwendung ins Tray minimieren** (Einstellungen › Allgemein, auch
  beim Installieren gefragt, aus als Standard) läuft ThixBill nach dem Schließen im Infobereich / in der Menüleiste weiter (Neue Rechnung, Ausgabe
  erfassen, Bibliothek wechseln) und steht auf dem Mac nur bei offenem Fenster im Dock; Autostart (aus als Standard), eigenes Setup,
  **Updates** (Prüfen und Installieren, auf Wunsch vollautomatisch), hell und dunkel, Richtlinien für Administratoren.

| | |
|---|---|
| ![Rechnungen](docs/images/main-invoices-light.png) | ![Rechnung](docs/images/main-invoice-light.png) |
| ![Entwurf](docs/images/main-invoice-draft-light.png) | ![Vorschau](docs/images/main-invoice-preview-light.png) |
| ![Ausgaben](docs/images/main-expenses-light.png) | ![Firma – Papier](docs/images/main-company-paper-light.png) |
| ![Serien](docs/images/main-recurring-dark.png) | ![Kunden](docs/images/main-customers-dark.png) |

## Die Ablage

```
Firma.json
Kunden/K-0001 Beispiel GmbH.json
Artikel/L-100 Gestaltung.json
Rechnungen/2026/RE-2026-0001 Beispiel GmbH.json   + .pdf (ZUGFeRD)
Rechnungen/Entwürfe/2026-12-05 Beispiel GmbH 1a2b3c.json
Angebote/2026/AN-2026-0001 Beispiel GmbH.json     + .pdf
Serien/Wartung Beispiel GmbH.json
Ausgaben/2026/2026-12-05 Telekom.json             + 2026-12-05 Telekom - Beleg.pdf
.thixbill/                                        Änderungsprotokoll je Computer, vergebene Nummern, Papierkorb
```

Alles im Detail: [docs/FORMAT.md](docs/FORMAT.md). MatBill als Bibliothek: [docs/MATBILL-API.md](docs/MATBILL-API.md).

## Installieren

- **Windows**: `ThixBillSetup.exe` aus den [Releases](https://github.com/Real-TTX/ThixBill/releases) – das Programm ist sein eigenes
  Setup (Installieren, Aktualisieren, Entfernen), pro Benutzer, ohne Administratorrechte.
- **macOS**: `ThixBill-macOS-arm64.dmg` (Apple Silicon) oder `-x64.dmg` (Intel) – ThixBill in „Programme“ ziehen.
- Auch über den **ThixLauncher**.

Kanäle: **Release** (`main`, `0.1.<Build>-<Datum>`), **Nightly** (`dev`, `nightly-<Build>-<Datum>`); lokale Builds heißen `local-<Datum>`.

## Entwickeln

```powershell
dotnet build ThixBill.slnx
dotnet test ThixBill.slnx
dotnet run --project src/ThixBill
dotnet run --project src/ThixBill -- --snapshot docs/images     # alle Fenster als Bilder (hell, dunkel)
```

.NET 10, Avalonia 11.3 mit MatDesktop, QuestPDF, ZUGFeRD-csharp, PdfPig, SQLite. Hinweise zum Code: [CLAUDE.md](CLAUDE.md).

© Matthias Schmoldt
