# EOE1700 Co-op — Kurulum / Installation (Kurulum 1.3.8, client v1.13.60)

- [Türkçe](#türkçe)
- [English](#english)

---

## Türkçe

### Bu sürümde neler var
- **Havan (mortar) düzeltmesi:** Havan mermisi artık namlunun ağzından çıkıyor. Eskiden eğimli haritalarda (ör. Mora Kalesi) mermi toprağın içinde doğup hemen patlıyordu.
- **Havan atış kontrolü:** Havanlar önce düşman toplarını, sonra sur arkasındaki kalabalıkları hedef alır. Her atıştan sonra düştüğü yere bakıp nişanını düzeltir.
- **RTS kamera (F10):** Savaşı yukarıdan izleyip emir verebilirsin. Co-op'u bozabilecek özellikleri kapalı: zamanı yavaşlatma/hızlandırma, başka askeri kontrol etme, taraf değiştirme.
- **Mod kontrolü:** Savaşta iki oyuncunun mod sürümü veya `ayarlar.txt` ayarları farklıysa ekranda sarı uyarı çıkar.

### Gereklilikler
Her şey **iki oyuncuda da aynı** olmalı.

1. **Mount & Blade II: Bannerlord 1.5.7** (Steam). Kurulum programı oyunu kendisi bulur.
2. **Harmony**: Bannerlord 1.5.7 ile uyumlu zip (ör. 2.4.3.249).
3. **Empires of Europe 1700 sürüm 1.5.7.1**. Zip dosyasının **adında `1.5.7.1` geçmeli.**
4. **Bannerlord Co-op 0.1.8** zip'i. **0.1.9 değil.** Steam Atölyesi'nden abone olunan Co-op kullanılmaz.
5. *(Sadece sunucuyu açacak kişi için)* **Co-op Dedicated Server kit 0.1.8** (klasör, .7z veya .zip).
6. **`EOE1700_Coop_Kurulum.exe`** (1.3.8). .NET kurmana gerek yok, exe her şeyi içinde taşır.

### Kurulum adımları
1. Oyunu kapat. Steam'de Bannerlord açık olmasın.
2. Harmony, EoE 1.5.7.1 ve Co-op 0.1.8 zip'lerini **İndirilenler** klasörüne koy (ya da `Masaüstü\eoe1700` klasörüne). Zip'leri açmana gerek yok.
3. Zip internetten geldiyse: zip'e sağ tıkla → **Özellikler** → altta **Engellemeyi kaldır** kutusunu işaretle → **Tamam**.
4. `EOE1700_Coop_Kurulum.exe` dosyasını çift tıklayarak aç. Pencere başlığında **"Kurulum 1.3.8 (v1.13.60"** yazmalı.
5. **"Gereklilikleri tara"** düğmesine bas. Listede her satır yeşil/OK olmalı. Eksik olan satır, hangi dosyanın bulunamadığını yazar.
6. Seçenekleri işaretle:
   - **Arkadaş / client kurulumu** → herkes işaretler.
   - **Sunucu paketi kur** → sadece sunucuyu açacak kişi.
   - **TR yama** ve **Ses yaması** → isteğe bağlı.
7. **"Kurulumu başlat"** düğmesine bas. Altta **"BAŞARILI — Kurulum tamamlandı"** yazana kadar bekle.

### Launcher (oyun açılış ekranı) ayarları
- **AÇIK:** Harmony, Coop, Europe1700, **EOE1700 Co-op Client Fix**. TR yama ve ses yaması kurduysan onlar da açık olsun.
- **KAPALI:** War Sails (NavalDLC), BirthAndDeath, FastMode.
- Co-op Server Manager'da **"Save Mods" düğmesine asla basma.**

### Oynamak
1. **Yeni oyun** başlat, haritada bir kez kaydet. Eski kayıtlar Co-op listesinde görünmeyebilir.
2. Host olacak kişi: ana menü → **Host Co-op Sandbox**. Dedicated sunucu kullanıyorsan kit klasöründeki `BannerlordCoopServerManager.exe` ile aç.
3. Arkadaşın Steam üzerinden katılır.
4. Savaş yerleşim ekranında **K** tuşuna bas. Basmazsan EoE topları yerleştirmez.
5. RTS kamera: savaşta **F10**.

### Sorun olursa
- Çökme penceresinde **EVET**'e bas.
- Şu dosyaları gönder:
  - `C:\ProgramData\Mount and Blade II Bannerlord\logs\` içindeki en yeni `rgl_log_*.txt`
  - oyun klasöründeki `bin\Win64_Shipping_Client\Coop_client.log`
- Ekranda sarı **"mod check ... DIFFERENT"** uyarısı çıktıysa, iki oyuncu da aynı Kurulum.exe ile yeniden kursun.

---

## English

### What is new in this version
- **Mortar (havan) fix:** the shell now leaves from the barrel mouth. Before, on sloped maps (e.g. the castle *empire_castle_g*) it was spawned inside the terrain and exploded at once.
- **Mortar fire control:** mortars aim at enemy guns first, then at crowds behind walls. After each shot they correct the aim from where the shell landed.
- **RTS camera (F10):** watch the battle from above and give orders. Co-op-unsafe parts are disabled: slow motion / fast forward, controlling other soldiers, switching sides.
- **Mod check:** in battle, a yellow warning appears if the two players have a different mod version or different `ayarlar.txt` settings.

### Requirements
Everything must be the **same on both players' PCs**.

1. **Mount & Blade II: Bannerlord 1.5.7** (Steam). The installer finds the game by itself.
2. **Harmony**: a zip that works with Bannerlord 1.5.7 (e.g. 2.4.3.249).
3. **Empires of Europe 1700 version 1.5.7.1**. The zip **file name must contain `1.5.7.1`.**
4. **Bannerlord Co-op 0.1.8** zip. **Not 0.1.9.** A Co-op subscribed on the Steam Workshop is not used.
5. *(Only for the person who runs the server)* **Co-op Dedicated Server kit 0.1.8** (folder, .7z or .zip).
6. **`EOE1700_Coop_Kurulum.exe`** (1.3.8). No .NET install is needed; the exe carries everything.

### Install steps
1. Close the game. Bannerlord must not be running in Steam.
2. Put the Harmony, EoE 1.5.7.1 and Co-op 0.1.8 zips into your **Downloads** folder (or into `Desktop\eoe1700`). You do not need to unzip them.
3. If a zip came from the internet: right-click the zip → **Properties** → tick **Unblock** at the bottom → **OK**.
4. Double-click `EOE1700_Coop_Kurulum.exe` to open it. The window title must say **"Kurulum 1.3.8 (v1.13.60"**.
5. Click **"Gereklilikleri tara"** (scan requirements). Every line in the list must be green / OK. A missing line tells you which file was not found.
6. Tick the options:
   - **Arkadas / client kurulumu** (player install) → everyone ticks this.
   - **Sunucu paketi kur** (server package) → only the person who runs the server.
   - **TR yama** (Turkish text) and **Ses yamasi** (sound patch) → optional.
7. Click **"Kurulumu baslat"** (start install). Wait until the bottom says **"BASARILI — Kurulum tamamlandi"** (success).

### Launcher settings
- **ON:** Harmony, Coop, Europe1700, **EOE1700 Co-op Client Fix**. If you installed the Turkish text or sound patch, turn those on too.
- **OFF:** War Sails (NavalDLC), BirthAndDeath, FastMode.
- In the Co-op Server Manager **never press "Save Mods"**.

### Playing
1. Start a **new game** and save once on the campaign map. Old saves may not show in the Co-op list.
2. The host: main menu → **Host Co-op Sandbox**. For a dedicated server, start it with `BannerlordCoopServerManager.exe` in the kit folder.
3. The friend joins through Steam.
4. On the battle deployment screen press **K**. Without it EoE does not place the cannons.
5. RTS camera: **F10** in battle.

### If something goes wrong
- In the crash window click **YES**.
- Send these files:
  - the newest `rgl_log_*.txt` from `C:\ProgramData\Mount and Blade II Bannerlord\logs\`
  - `bin\Win64_Shipping_Client\Coop_client.log` in the game folder
- If a yellow **"mod check ... DIFFERENT"** warning appears, both players reinstall with the same Kurulum.exe.

---

### Credits / third-party
- Empires of Europe 1700 team (incl. BattleArtilleryReworked) — this project is a fan compatibility patch, not an official EoE release.
- Bannerlord Co-op team, and Coodsz for review notes.
- **RTS Camera v5.5.5** by Li Zhenhuan — MIT license (`RTSCamera_LICENSE.txt` in the client module).
- **Harmony** by Andreas Pardeike — MIT license.
