# UnoVoid

Shell desktop bergaya macOS + Dynamic Island yang sangat ringan untuk Windows 11/10 (single-file `.exe`, tanpa dependensi eksternal, konsumsi RAM rendah).

## Fitur Utama

- **Dynamic Island (Smart Notch)**:
  - Preview kapsul OLED di tepi atas layar dengan cover album, lirik sinkron (LRCLIB), dan waveform reaktif audio.
  - **Wide Lyrics Mode** 2 kolom (cover + kontrol musik + timeline di kiri, 3 baris lirik sinkron yang menyala baris per baris di kanan) dengan ambient glow mengikuti warna cover album.
  - Hub 4 tab: **Media**, **File Shelf** (drag & drop 2 arah), **Fokus** (Pomodoro + air minum), dan **Jadwal Sholat** (Kemenag RI).
- **Dock & Menu Bar Liquid Glass**:
  - Efek kaca refraksi optik, animasi zoom halus, audio-reactive glow, mode Classic & Floating Menu Bar, Control Center, Calendar, Wi-Fi, dan Screen Time lokal.
- **Spotlight Search & Launchpad**:
  - Pencarian aplikasi cepat + kalkulator instan (`Alt + Spasi` atau `Win + S`).
- **Desktop Widgets**:
  - Jam + cuaca lokal, ring baterai/CPU/RAM, photo frame, dan catatan cepat.
- **Ringan & Cepat**:
  - Menggunakan `CreateDIBSection` zero-copy untuk layered window dan manajemen memori berkala.

## Unduh

Ambil file `UnoVoid.exe` siap pakai dari halaman [Releases](https://github.com/uno-void/UnoVoid/releases) lalu jalankan langsung (tidak perlu install).

Untuk mengembalikan Taskbar Windows secara manual jika dibutuhkan:
```powershell
.\UnoVoid.exe --restore-taskbar
```

## Build dari Source

Membutuhkan Windows dengan .NET Framework 4.x (`csc.exe` bawaan Windows):

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

Jalankan self-test:
```powershell
.\UnoVoid.exe --self-test
```
