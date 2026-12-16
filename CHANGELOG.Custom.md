# ImageCrystal Custom — Changelog (vs natywny ImageCrystal 9.9.1)

Lekka, przenośna kompilacja **win-x64** (wymaga zainstalowanego środowiska **.NET 10 Desktop Runtime**, bez jego dołączania do paczki).

---

## 1. System zakładek (styl Windows 11 / przeglądarkowy)
- **Nowy pasek zakładek (`ModernTabBar`)**:
  - Dopasowany do motywu aplikacji (ciemny/jasny + kolor akcentu Windows), czysty wygląd bez obramowań 1 px, z nazwą pliku, pełną ścieżką w podpowiedzi po najechaniu, przyciskiem `×` oraz przyciskiem `+`.
  - **Przeciąganie kolejności kart na żywo** — zarówno **myszką**, jak i **palcem (touch)** z automatycznym przewijaniem paska przy krawędziach, gdy kart jest bardzo dużo.
  - **Środkowy przycisk myszy** na najechaną kartę zamyka ją.
  - **Kółko myszy** przewija przepełniony pasek wyłącznie po najechaniu kursorem nad pasek (nie przybliża zdjęcia pod spodem).
- **Integracja z `Settings → Layout`**:
  - **Tab bar** jest 4. przeciągalnym elementem mapy układu (góra/dół, kolejność 0–3).
- **Inteligentna widoczność i tryb hybrydowy (auto-hide overlay)**:
  - Przy **mniej niż 2 kartach** pasek nigdy się nie pojawia (0 px, niezależnie od ustawień).
  - Przy **≥ 2 kartach**: włączony = zadokowany w swoim slocie z Layoutu; wyłączony = chowa się całkowicie i wysuwa jako nakładka (overlay) bez przesuwania zdjęcia po najechaniu kursorem lub dotknięciu w pełne pole 2D paska (przy `order 0` zakotwiczony przy samej krawędzi okna).
  - Opcja **Hide toolbar and tab bar in Full Screen mode** automatycznie chowa Tab bar w tryb wysuwany na pełnym ekranie (`F11`) i przywraca go po wyjściu.
- **Niezależność każdej karty (bez zjadania RAM-u)**:
  - Każda karta ma własny folder/listę zdjęć, własny aktualny tryb zoomu (w tym własny Smart Lock Zoom), własną pozycję scrolla i własny stos `Undo`. Karty w tle nie trzymają ciężkich bitmap w pamięci RAM.
- **Otwieranie nowych kart**:
  - Kliknięcie kolejnego zdjęcia w Eksploratorze (przy odznaczonym `Allow multiple instances`), **Open file (`Ctrl+O`)** (obsługuje wybór wielu plików naraz) oraz **przeciągnięcie plików** na okno lub pasek zakładek otwierają zdjęcia w nowych kartach (lub przełączają na istniejącą kartę, jeśli ten plik już jest otwarty).
- **Przywracanie zamkniętych kart (`Ctrl+Shift+T`)**:
  - Stos do 25 ostatnio zamkniętych kart z przywracaniem na pierwotną pozycję wraz ze stanem zoomu, scrolla i `Undo`.

---

## 2. Zoom i Smart Lock Zoom
- **Domyślny tryb startowy: `Scale to fit`** + nowa lista **Default zoom mode on startup** w **Settings → Viewer → Zooming**.
- **Tryb zoomu w obrębie sesji / karty**: przełączanie trybów podczas oglądania nie nadpisuje domyślnego trybu startowego w `igconfig.json` i wyświetla wyśrodkowane mini-potwierdzenie aktywnego trybu (np. *Scale to fit*, *Scale to fill*, *Lock zoom ratio*).
- **Smart Lock Zoom** (z przełącznikiem w **Settings → Viewer → Zooming**, domyślnie włączony):
  - Zamiast sztywnego procentu powiększenia pamięta **szerokość zajmowaną przez zdjęcie na ekranie (boczne marginesy)** niezależnie od rozdzielczości obrazów — aktywny od razu od pierwszego wczytanego zdjęcia, także przy starcie bezpośrednio w `LockZoom`.
  - Odznaczenie w ustawieniach przywraca klasyczny, procentowy `LockZoom`.
- Naprawiony błąd upstreamu w `ViewerCanvas.SetZoomMode`, gdzie flaga `IsZoomModeChange` zawsze zwracała `false`.

---

## 3. 3-stanowy przełącznik pozycji scrolla
- **Przycisk na pasku narzędzi + menu + bindowalny skrót**:
  - **Center (default)** — klasyczne wyśrodkowanie obrazu.
  - **Always top** — każde zdjęcie otwiera się od samej górnej krawędzi.
  - **Remember** — przenosi proporcjonalną pozycję scrolla (0%–100% osobno dla osi pionowej i poziomej) pomiędzy zdjęciami bez zerowania po minięciu małych, nieprzewijalnych obrazów.
  - Przywracanie scrolla wykonuje się po `Window Fit` z wstrzymaniem zapisu podczas ładowania podglądu.

---

## 4. Cofanie (`Undo`) i odblokowana zakładka `Settings → Keyboard`
- **Cofanie operacji na plikach (`Ctrl+Z`, bindowalne)**:
  - Cofanie **usunięcia do Kosza Windows** (natywny parser plików `$I`/`$R` Kosza Windows 10/11 i Vista z obsługą Unicode i ochroną przed nadpisaniem istniejącego pliku).
  - Cofanie **zmiany nazwy (`F2`)** z synchronizacją listy zdjęć, galerii i tytułu zakładki.
- **Odblokowana i dokończona zakładka `Settings → Keyboard`**:
  - Wyszukiwanie, edycja i resetowanie wszystkich skrótów menu bezpośrednio w ustawieniach.
  - Poprawiona obsługa skrótów z klawiszem `Tab` (`Ctrl+Tab`, `Ctrl+Shift+Tab`) w `FrmMain.ProcessCmdKey` oraz oknie wyboru skrótu `FrmHotkeyPicker`.
  - Obsługa bindowania **środkowego przycisku myszy (`MButton`, także z modyfikatorami typu `Ctrl+MButton`)** bezpośrednio w **Settings → Keyboard** (nadpisuje domyślne kliknięcie kółkiem na zdjęciu, nie koliduje ze środkowym klikiem zamykającym kartę na pasku zakładek).
  - Odchudzone i uporządkowane **menu kontekstowe (PPM)**: **Open file…** na samej górze, dodane **Settings**, **Tab bar** oraz zawsze dostępne **Undo** po usunięciu ostatniego zdjęcia; usunięte rzadkie pozycje zaśmiecające PPM (nadal dostępne w głównym menu `≡`).
  - Domyślne skróty: `Ctrl+Z` (Undo), `Shift+T` (Tab bar), `Ctrl+Tab` (Next tab), `Ctrl+Shift+Tab` (Previous tab), `Ctrl+Shift+T` (Reopen closed tab), `Ctrl+W` (Close tab — przy ostatniej karcie zamyka okno; `Esc` zamyka całe okno bez kolizji z `Ctrl+W`).

---

## 5. Poprawki stabilności, pamięci i bezpieczeństwa (audyt ImageCrystal 9.9.1)
- Poprawione odtwarzanie zminimalizowanego obrazu (offload) po zmianie rozmiaru okna, maksymalizacji i zmianie DPI oraz wyścig anulowania w `ReloadOffloadedImageAsync`.
- Poprawki wielowątkowości w `NeighbourImageCache` (`DisposeOrDeferLocked`, odczyt `GetMetadata` poza lockiem, niewrażliwość na wielkość liter w `SingleFrameFormats`).
- Zabezpieczenie granic indeksu `Gallery.Items.RemoveAt` przy znikających i usuwanych plikach.
- Synchronizacja mutexem i cache znacznika czasu w `Config.ReloadPhotoPreferences`.
- Zabezpieczenie 64-bitowych offsetów i wymiarów 0 px w `MagickBitmap`, dodatkowa blokada schematów `ws`/`wss`/`ftp` w `Web2` oraz bezpieczniejszy zapis w `PhotoSessionWriter`.

---

## 6. Build CI (GitHub Actions) i testy automatyczne
- Lekka paczka portable `win-x64` (`SelfContained=false`) z weryfikacją braku dołączonego `coreclr.dll`.
- Automatyczne publikowanie GitHub Releases przy tagach `v*` wraz z tym changelogiem.
- Naprawiony deadlock `SynchronizationContext` w `SmokeTests` oraz nowe zestawy testów automatycznych (`Stage2Tests` i `Stage3Tests`).
