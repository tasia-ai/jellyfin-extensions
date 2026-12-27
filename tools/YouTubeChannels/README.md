# Automatyczne subskrypcje YouTube w Jellyfinie

[Pobierz Tasia YouTube Channels 1.5.0](https://raw.githubusercontent.com/tasia-ai/jellyfin-extensions/main/repository/Tasia.YouTube.Channels.1.5.0.zip)

## Jednorazowe parowanie

1. Zaktualizuj wtyczkę serwera do 1.5.0, uruchom ponownie Jellyfina i odśwież Jellyfin Web. Każda osoba powinna korzystać z własnego profilu przeglądarki i własnego konta Jellyfin.
2. Rozpakuj ZIP na komputerze. W Chrome otwórz `chrome://extensions`, a w Edge `edge://extensions`. Włącz tryb dewelopera, wybierz **Załaduj rozpakowane** i wskaż folder zawierający manifest.json. Jeśli masz 1.4.0, zastąp zawartość starego folderu i kliknij **Odśwież** przy rozszerzeniu.
3. Na swoim koncie Jellyfin Web przez HTTPS wybierz **▶ YouTube → My channels → Pair browser**. Skopiuj prywatny kod. Działa tylko raz przez 10 minut. Nie wklejaj go do paska adresu ani na czacie. HTTP działa tylko na localhost i 127.0.0.1.
4. Otwórz [subskrypcje YouTube](https://www.youtube.com/feed/channels) na swoim koncie. Kliknij rozszerzenie, wklej kod, wybierz **Połącz i synchronizuj** i sprawdź adres serwera przed potwierdzeniem uprawnień.
5. Po pierwszej synchronizacji otwórz ponownie **My channels** lub **YouTube → Moje kanały** na urządzeniu zalogowanym na ten sam profil Jellyfin. Biblioteka natywna wymaga włączonego odtwarzania i widoku osobistego w ustawieniach serwera.

## Co dzieje się później

Rozszerzenie uruchamia synchronizację po sparowaniu i planuje aktualizację co 12 godzin, gdy przeglądarka działa. Tymczasowo otwiera kartę YouTube w tle i przewija listę. Nie zamykaj jej podczas odczytu. Możesz też wybrać **Synchronizuj teraz**. Ostatni wynik zobaczysz w rozszerzeniu. Wtyczka serwera pobiera ostatnie publiczne filmy przy otwieraniu kanału i przechowuje wynik do 10 minut.

Domyślnie synchronizacja dodaje kanały i aktualizuje ich nazwy. Włącz opcję usuwania, jeśli chcesz usuwać kanały niewidoczne w dwóch kolejnych pełnych odczytach oddzielonych co najmniej 6 godzinami. Nie dotyczy ręcznych importów. Pusty odczyt nie czyści listy. Zmiany układu strony lub opóźnione ładowanie mogą uniemożliwić odczyt albo sprawić, że niepełna lista zostanie uznana za pełną. Usunięty ręcznie kanał nadal subskrybowany na YouTube może wrócić przy synchronizacji.

## Prywatność i odłączenie

Wtyczka obsługuje jedną przeglądarkę na konto Jellyfin. Nowe parowanie zastępuje poprzedni klucz. Rozszerzenie przechowuje lokalnie adres serwera, klucz do zapisu kanałów i skrót adresu zdjęcia profilowego. Zmiana zdjęcia może wymagać ponownego parowania. Konta używające tego samego zdjęcia mogą nie zostać rozróżnione, dlatego nie przełączaj kont Google w sparowanym profilu. Przed przejściem na inny profil odłącz synchronizację.

Rozszerzenie prosi o dostęp do YouTube i wybranego serwera przy parowaniu. Do Jellyfina wysyła identyfikatory i nazwy maksymalnie 2000 kanałów. Nie przekazuje sesji Google ani hasła do Jellyfina. Dane synchronizowane są w jednym kierunku. Wypisanie się z kanału w Jellyfinie nie zmienia subskrypcji na YouTube.

**Zatrzymaj i zapomnij** w rozszerzeniu zatrzymuje harmonogram i usuwa lokalny klucz. **Disconnect browser** w Jellyfin Web unieważnia klucz na serwerze i usuwa kanały z automatycznej synchronizacji. Ręczne importy pozostają. Aby całkowicie odłączyć, wykonaj oba kroki.

## Ręczny import

W rozszerzeniu wybierz **Ręczny eksport CSV** na stronie subskrypcji. Potem otwórz **My channels**, wskaż subscriptions.csv i wybierz **Import privately**. Alternatywnie użyj pliku subscriptions.csv z [Google Takeout](https://takeout.google.com/).
