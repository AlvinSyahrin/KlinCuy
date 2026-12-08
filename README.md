# KlinCuy

**KlinCuy** is a free, open-source Windows 10/11 cleaner and optimizer built with WinUI 3. Every destructive action goes through one safety layer: Recycle Bin instead of permanent delete, quarantine with restore, `.reg` registry backup before edits, and a Dry-Run mode that shows what would happen without touching anything.

**KlinCuy** adalah aplikasi pembersih dan pengoptimal gratis serta open-source untuk Windows 10/11 berbasis WinUI 3. Semua aksi yang menghapus atau mengubah sistem melewati satu lapisan pengaman: file dibuang ke Recycle Bin (bukan dihapus permanen), file mencurigakan masuk karantina dan bisa dipulihkan, registry dicadangkan ke `.reg` sebelum diubah, dan mode Dry-Run aktif secara bawaan agar Anda bisa melihat hasil tanpa mengubah apa pun.

---

## Features / Fitur (11 Modul)

| # | Module | English | Bahasa Indonesia |
| --- | --- | --- | --- |
| 1 | **Smart Scan** | 1-click scan across Junk, Malware, and Autostart with a unified review | Pindai 1 klik untuk Junk, Malware, dan Autostart dengan ringkasan terpadu |
| 2 | **Junk Cleaner** | Temp files, browser caches (28+ apps), Windows Update leftovers, crash dumps | File sementara, cache browser (28+ aplikasi), sisa Windows Update, crash dump |
| 3 | **Malware Scanner** | Microsoft Defender scan, hash/heuristic checks, quarantine with restore, optional VirusTotal lookup | Pindai Microsoft Defender, cek hash/heuristik, karantina yang bisa dipulihkan, cek VirusTotal (opsional) |
| 4 | **App Uninstaller** | Win32, Store, Steam, and Epic apps with leftover file and registry scan | Aplikasi Win32, Store, Steam, dan Epic beserta pemindaian sisa file dan registry |
| 5 | **Storage Analyzer** | Interactive folder size treemap with drill-down for any drive | Peta ukuran folder (treemap) interaktif dengan drill-down untuk setiap drive |
| 6 | **Large & Duplicate Files** | Find large files and exact SHA-256 duplicates, keep newest or oldest | Cari file besar dan duplikat identik (SHA-256), pilih pertahankan yang terbaru atau terlama |
| 7 | **Autostart** | Enable, disable, or remove startup entries with publisher and impact info | Aktifkan, nonaktifkan, atau hapus program startup dengan info publisher dan dampaknya |
| 8 | **Tasks & Services** | Review scheduled tasks and Windows services with Safe/Caution/Critical filters | Tinjau scheduled task dan Windows service dengan filter Safe/Caution/Critical |
| 9 | **Context Menu** | Clean up right-click shell verbs and handlers with `.reg` backup | Rapikan menu klik kanan (shell verbs & handlers) dengan cadangan `.reg` |
| 10 | **Persistence Detector** | Audit suspicious autorun locations (Winlogon, IFEO, WMI, and more) | Deteksi lokasi autorun mencurigakan (Winlogon, IFEO, WMI, dan lainnya) |
| 11 | **Performance & Lag Optimizer** | Trim standby RAM working sets, switch power plan, toggle Game Mode & Visual FX, and pause safe background hogs | Kurangi pemakaian RAM berlebih, atur power plan, aktifkan Game Mode & Visual FX, serta hentikan sementara proses latar belakang yang aman |

Every item carries a risk label: **Safe**, **Caution**, or **Critical**. Labels always use an icon and text, never color alone. You can also manage **History & Settings** (Light/Dark/System theme, Indonesian/English language, in-app updates with release notes, Quarantine Vault restore, and `.reg` Backup restore).

Setiap item punya label risiko: **Safe** (aman), **Caution** (hati-hati), atau **Critical** (kritis). Label selalu memakai ikon dan teks, tidak hanya warna. Anda juga bisa mengatur **History & Settings** (tema Light/Dark/System, bahasa Indonesia/English, pembaruan aplikasi beserta catatan rilis, pemulihan Karantina, dan pemulihan cadangan `.reg`).

---

## Dry-Run Mode & Safety / Mode Dry-Run & Keamanan

**English.** Dry-Run is **ON by default**. While it is on, KlinCuy scans and reports what it *would* delete, quarantine, or tweak, without modifying any file, registry key, process, or service. Turn Dry-Run off from the toggle in the header when you are ready to apply changes.

**Bahasa Indonesia.** Mode Dry-Run **AKTIF secara bawaan**. Selama aktif, KlinCuy hanya memindai dan melaporkan apa yang *akan* dihapus, dikarantina, atau dioptimalkan, tanpa menyentuh file, registry, proses, atau service Anda. Matikan tombol Dry-Run di bagian atas aplikasi jika Anda sudah siap menjalankan perubahan.

Where KlinCuy stores safety data / Lokasi data pengaman KlinCuy:

| Folder | Purpose / Fungsi |
| --- | --- |
| `%LocalAppData%\CleanMyWindows\Quarantine\` | Quarantined files + JSON metadata / File karantina + metadata JSON |
| `%LocalAppData%\CleanMyWindows\Backups\` | Registry `.reg` exports / Cadangan registry `.reg` |
| `%LocalAppData%\CleanMyWindows\Secrets\` | DPAPI-encrypted secrets (VirusTotal API key) / Kunci API terenkripsi DPAPI |

---

## Download & Run (Portable) / Unduh & Jalankan (Portable)

**Requirements / Kebutuhan:** Windows 10 version 1809 (build 17763) or newer, 64-bit (x64).

1. **Download / Unduh:** Open the [GitHub Releases](../../releases) page and download `KlinCuy-win-x64.zip` (and optionally `KlinCuy-win-x64.zip.sha256` to verify the checksum).
   Buka halaman [GitHub Releases](../../releases) lalu unduh `KlinCuy-win-x64.zip` (dan opsional `KlinCuy-win-x64.zip.sha256` untuk cek keaslian file).
2. **Extract / Ekstrak:** Extract the zip to any folder, for example `D:\Tools\KlinCuy`.
   Ekstrak file zip ke folder mana saja, misalnya `D:\Tools\KlinCuy`.
3. **Run / Jalankan:** Double-click `KlinCuy.exe`. No installer and no separate .NET runtime needed.
   Klik dua kali `KlinCuy.exe`. Tidak perlu installer dan tidak perlu menginstal .NET runtime terpisah.
4. **Admin Rights (Optional) / Hak Admin (Opsional):** Some actions (Windows Services, `HKLM` registry, power plan tweaks, RAM trim) need administrator rights. Click **Relaunch as Admin** in the header or right-click `KlinCuy.exe` and choose **Run as administrator**.
   Beberapa fitur (Windows Services, registry `HKLM`, pengaturan power plan, pembersihan RAM) membutuhkan hak admin. Klik **Relaunch as Admin** di header atau klik kanan `KlinCuy.exe` lalu pilih **Run as administrator**.

### Build from Source / Build dari Source Code

Requires the .NET 8 SDK. / Membutuhkan .NET 8 SDK.

```powershell
dotnet restore CleanMyWindows.sln
dotnet build CleanMyWindows.sln -c Release -p:Platform=x64
dotnet test tests/CleanMyWindows.Core.Tests/CleanMyWindows.Core.Tests.csproj -c Release --no-build

# Self-contained portable publish / Build portable mandiri
dotnet publish src/CleanMyWindows.App/CleanMyWindows.App.csproj -c Release -r win-x64 --self-contained true -p:Platform=x64 -p:WindowsPackageType=None -o Publish/KlinCuy-win-x64
```

---

## Project Layout / Struktur Project

```text
src/
  CleanMyWindows.Core/       Models, safety layer (Dry-Run, Recycle Bin, quarantine, backups, DPAPI), service contracts
  CleanMyWindows.Platform/   Windows implementations (cleaners, security, uninstaller, storage, autostart, performance, persistence)
  CleanMyWindows.App/        WinUI 3 desktop app (KlinCuy)
tests/
  CleanMyWindows.Core.Tests/ xUnit unit & wiring tests
```

## License / Lisensi

MIT. See [LICENSE](LICENSE).
