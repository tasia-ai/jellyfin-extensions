# Moje kanały z YouTube

[Pobierz rozszerzenie Tasia YouTube Channels 1.4.0](https://raw.githubusercontent.com/tasia-ai/jellyfin-extensions/main/repository/Tasia.YouTube.Channels.1.4.0.zip)

1. Rozpakuj ZIP na komputerze. W Chrome otwórz `chrome://extensions`, a w Edge `edge://extensions`. Włącz tryb dewelopera, wybierz **Załaduj rozpakowane** i wskaż folder zawierający manifest.json.
2. Zaloguj się do YouTube w zwykłej karcie i przejdź do [listy subskrypcji](https://www.youtube.com/feed/channels). Upewnij się, że wybrany jest właściwy profil.
3. Kliknij rozszerzenie **Tasia • YouTube channels for Jellyfin** i wybierz **Zbierz kanały**. Pozostaw okienko otwarte do zakończenia przewijania. Sprawdź liczbę kanałów, wybierz **Pobierz CSV**.
4. Na swoim koncie Jellyfin Web wybierz **▶ YouTube → My channels**. Wskaż pobrany plik subscriptions.csv, sprawdź podgląd i kliknij **Import privately**.
5. Na TV i telefonie przejdź do **YouTube → Moje kanały** lub **Moje YouTube → Moje kanały**. Administrator musi włączyć bibliotekę osobistą i odtwarzanie natywne. Zawartość publicznego kanału odświeża się po otwarciu z pamięcią podręczną do 10 minut.

Rozszerzenie wymaga uprawnień activeTab i scripting. Po kliknięciu przegląda karty kanałów na otwartej stronie subskrypcji i zapisuje lokalny plik z identyfikatorami, publicznymi linkami i nazwami. Nie wymaga dostępu do cookies ani hasła do Jellyfina. Chroń plik CSV, bo ujawnia Twoje subskrypcje.

Jeśli interfejs YouTube nie udostępnia identyfikatora lub nie załaduje wszystkich kart, import może być częściowy. Uzupełnij go plikiem subscriptions.csv z [Google Takeout](https://takeout.google.com/). Import scala duplikaty. Powtórz go dla nowych subskrypcji. Kanały usuwasz lokalnie przez **Remove**. Zmiany nie wpływają na konto Google.
