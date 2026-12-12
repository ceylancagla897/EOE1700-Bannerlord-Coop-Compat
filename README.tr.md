# Empires of Europe 1700 — Bannerlord Co-op uyumluluğu

**Empires of Europe 1700** ile **Bannerlord Co-op** birlikte oynanır.

Birlikte test edildi: **Bannerlord v1.5.7**, **Co-op 0.1.8**, **Europe1700 v1.5.7.1**, Harmony 2.4.2.248.

| Parça | Sürüm | Nerede |
| --- | --- | --- |
| İstemci modülü `DedicatedServer.EOE1700CoopClient` | **v1.13.60** | her oyuncunun oyunu |
| Sunucu modülü `DedicatedServer.EOE1700Compat` | **v0.6.0** | sadece dedicated sunucu kiti |
| Resolver shim `EOE1700ServerShim.dll` | v0.6.0 | sunucudaki Europe1700 kopyasının içinde |
| Co-op veri düzeltmesi `coop_minor_factions.xml` | — | oyuncular **ve** sunucu |

> English: [README.md](README.md)

## En kolay yol: kurulum programı (EOE1700_Coop_Kurulum.exe)
Tüm gereklilikleri ve adımları tek tek anlatan rehber (Türkçe + İngilizce): **[docs/KURULUM_INSTALL.md](docs/KURULUM_INSTALL.md)**.

İstemci v1.13.60 ile gelenler: havan mermisi artık namludan çıkıyor (eğimli kale haritalarında namluda patlama bitti), havanların kendi atış kontrolü ve isabet düzeltmesi, RTS kamera (F10, Co-op’u bozan kısımları kapalı), savaşta mod sürümü / ayar kontrolü.

Kurulum programı değiştirilmiş EoE dosyaları içerdiği için EoE ekibinden izin gelene kadar sadece özel olarak paylaşılır. Aşağıdaki elle kurulum adımları bu depodan EoE dosyası gerektirmez.

## İki oynama yolu

### A) Oyundan host (kolay)
1. Co-op **0.1.8**’i el ile `Modules\Coop` içine kur (Steam Workshop klasörü değil).
2. `coop/coop_minor_factions.xml` dosyasını `Modules\Coop\ModuleData\coop_minor_factions.xml` üzerine kopyala.
3. `client/Module/DedicatedServer.EOE1700CoopClient` klasörünü `Modules\` altına kopyala.
4. Europe1700 veya Co-op zip’ten geldiyse dosyaları aç (Yönetici PowerShell):
   `Get-ChildItem "<Modules>\Europe1700" -Recurse | Unblock-File` (`Coop` için de aynı).
5. Launcher: **Harmony, Coop, Europe1700, EOE1700 Co-op Client Fix** AÇIK.  
   **War Sails, BirthAndDeath, FastMode** KAPALI.
6. Yeni Oyun → kaydet → **Host Co-op Sandbox**. Arkadaş Steam’den katılır.
7. Savaş yerleşiminde **K**’ye bas (basılmazsa EoE topları dizmez).

StoryMode notu: istemci v1.13.40’tan önce alınmış kayıtlar Co-op host listesinde görünmez. Bu sürümden sonra **yeni oyun** başlat.

Oyuncu adımlarının tamamı: [`docs/INSTALL.txt`](docs/INSTALL.txt).

### B) Ayrı sunucu (ileri seviye)
Co-op dedicated server kiti 0.1.8 ve kit içinde **tam** Europe1700 kopyası gerekir, sonra:

```text
python tools\make_server_map.py "<oyun>\Modules\Europe1700" "<repo>\server\Module_DedicatedServer.EOE1700Compat"
dotnet build server\shim\EOE1700ServerShim.csproj -c Release
python tools\patch_europe1700_server.py "<kit>\engine\Modules\Europe1700"
```

`server/Module_DedicatedServer.EOE1700Compat` klasörünü `<kit>\engine\Modules\` altına kopyala.  
Co-op Server Manager’da **“Save Mods”**’a basma.

Sunucu adımlarının tamamı: [`docs/SERVER_INSTALL.txt`](docs/SERVER_INSTALL.txt).

## Modüller ne yapıyor?

**İstemci:** Co-op’ta top senkronu, yön/namlu düzeltmeleri, StoryMode gizleme düzeltmesi, istemcide klan altını atlama, deniz savaşında Co-op’a bırakma.

**Sunucu:** Soyulmuş EoE haritası, araziye göre savaş sahnesi, yol/atölye tanıları, 0.1.8’de obfuscate harita sınıfını tip ile bulma, Europe1700’den önce Harmony resolver (shim).

## Lisans uyarısı
Bu depo Empires of Europe 1700’ün DLL, XML veya türetilmiş sunucu haritasını **içermez**. Bunları kendi EoE kurulumundan araçlarla üret. Bizim kaynak kodumuz ve kendi DLL’lerimiz MIT.

## Derleme

```powershell
dotnet build client\EOE1700CoopClient.csproj -c Release
dotnet build client\EOE1700CoopClient.CannonSync.csproj -c Release
dotnet build server\compat\EOE1700Compat.csproj -c Release -p:KitDir="C:\yol\BannerlordCoop-DedicatedServer-Win64-v0.1.8"
dotnet build server\shim\EOE1700ServerShim.csproj -c Release -p:KitDir="C:\yol\BannerlordCoop-DedicatedServer-Win64-v0.1.8"
```

## Loglar
- İstemci: `C:\ProgramData\Mount and Blade II Bannerlord\logs\rgl_log_*.txt` — etiket `[EOE1700CoopClient]`
- Sunucu: `Documents\Mount and Blade II Bannerlord\CoopData\DedicatedServer\logs\coop-server-*.log` — etiket `[EOE1700Compat]`
