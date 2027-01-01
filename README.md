# MusicPlayer

Pemutar musik lokal untuk Windows (WinUI 3) dengan tampilan ala Apple Music, yang mengutamakan kualitas audio: pemutaran
bit-perfect lewat WASAPI exclusive mode, pemeriksaan kualitas sumber, dan lirik tersinkron lengkap dengan cara baca dan
terjemahannya.

## Fitur

- **Library**: scan folder musik (FLAC, MP3, WAV, AAC, M4A), lalu jelajahi Albums, Artists, Songs, Genres, dan Folders,
  ditambah Recently Added, Recently Played, Most Played, dan pencarian. Folder yang dipindah bisa diarahkan ke lokasi
  barunya (Settings → Change location) tanpa kehilangan riwayat putar, favorit, dan playlist.
- **Kembali ke hasil pencarian.** Setelah membuka album, artis, atau detail lagu, tekan **Back** atau
  **Alt+←** untuk kembali ke kata kunci terakhir dan posisi yang tadi dilihat. Fokus mengikuti hasil yang dibuka,
  meski urutannya berubah. Jika hasil itu sudah hilang, fokus kembali ke kotak pencarian.
  **Alt+→** membuka lagi halaman detail selama kata kunci belum diganti.
- **Navigasi library.** Di Albums, Artists, Songs, playlist, dan folder, **Alt+←** dan **Alt+→** mengembalikan
  posisi gulir, pilihan, dan fokus tiap kunjungan. Dua entri lagu yang sama di playlist tetap dibedakan.
  Setiap folder di riwayat juga mengingat urutan dan filter saat ditinggalkan.
- **Saat scan selesai**, daftar yang terbuka dan hasil pencarian ikut diperbarui. AppMus mempertahankan
  urutan, filter, dan posisi item yang masih ada. Jika lagu yang dipilih hilang, pilihannya dilepas.
  File favorit yang hilang tidak ikut dihitung di folder. Bintangnya kembali saat file ditemukan lagi di path yang sama.
- **Pemutaran**: WASAPI exclusive mode yang bit-perfect, gapless (lagu berikutnya menyambung tanpa jeda), dan otomatis
  pindah ke shared mode kalau perangkatnya tidak bisa dipakai. Tersedia juga pilihan perangkat output, volume aplikasi yang terpisah dari volume DAC, shuffle, repeat, Autoplay,
  antrean Playing Next dan History, MiniPlayer, layar penuh, serta tombol media Windows. Tombol Previous, Play/Pause,
  dan Next juga ada di thumbnail taskbar. Menutup jendela tetap memutar lagu dari ikon di notification area (bisa
  dimatikan, dan minimize ke notification area bisa dinyalakan, di Settings → Window). Sleep timer (ikon bulan di kanan
  atas) mem-pause lagu setelah 15 menit sampai 2 jam, atau berhenti setelah lagu atau album ini selesai tanpa lagu
  berikutnya sempat berbunyi.
- **Playing Next.** Klik kanan lagu dan pilih **Play One (Keep Queue)** untuk memutarnya sekarang sambil
  mempertahankan antrean. **Play from Here (Replace Queue)** dan klik dua kali memulai daftar yang sedang dibuka
  dari baris pilihan. **Play Next** menyisipkan pilihan di depan, sedangkan **Add to Queue** menambahkannya
  setelah lagu pilihanmu, sebelum Autoplay. Kalau belum ada lagu aktif, keduanya memutar lagu pertama.
  **Undo** di Playing Next atau **Ctrl+Z** mengembalikan satu perubahan terakhir setelah menghapus lagu,
  mengosongkan atau mengganti antrean. Lagu aktif dan posisi putar tetap. Undo berlaku sampai antrean berubah
  lagi atau pemutaran maju ke lagu berikutnya.
- **Simpan antrean.** Klik ikon simpan di Playing Next untuk membuat playlist dari lagu berikutnya.
  Urutan dan duplikat mengikuti antrean saat diklik, termasuk saat Shuffle aktif. Lagu aktif dan History
  tidak ikut. **Include Autoplay** mengikutsertakan rekomendasi. Jika ada file di luar library, pilih
  **Save library songs only** untuk menyimpan bagian yang tersedia atau **Export M3U** untuk seluruh pilihan.
  AppMus tidak menambahkan folder secara otomatis.
- **Lanjutkan sesi terakhir.** AppMus memulihkan lagu dan antrean dalam keadaan dijeda. Kalau drive musik belum
  tersambung dan lagu masih tercatat di library, posisi terakhir tetap tersimpan meski AppMus ditutup lagi.
  Sambungkan drive di lokasi yang sama lalu tekan Play untuk melanjutkan. Kalau lagu terakhir tidak ditemukan,
  AppMus menyiapkan lagu pertama dari Playing Next yang masih tersedia, dijeda di 0:00.
- **File di luar library.** Lagu lokal yang dibuka dari Explorer atau diseret ke AppMus ikut dipulihkan
  beserta posisi dan antreannya tanpa ditambahkan ke library. Jika file sudah dipindah, AppMus melewatinya.
  Kalau kamu membuka lagu dari Explorer saat AppMus masih memulihkan sesi, pilihan baru didahulukan.
  Membuka lagu lain saat folder besar masih dibaca membatalkan pilihan sebelumnya. File yang kemudian
  diseret ke Playing Next tetap ditambahkan sesuai urutan permintaan.
- **Wrapped**: ringkasan setahun mendengarkan dari riwayat putar: waktu dengar, lagu, artis, album, dan genre teratas,
  bulan dan waktu mendengarkan, porsi Hi-Res/lossless/lossy, serta beberapa fakta kecil. Lagu teratasnya bisa langsung
  diputar atau disimpan sebagai playlist.
- **Lirik**: dari tag, file `.lrc`, atau [LRCLIB](https://lrclib.net). Ada editor lirik, dan lapisan cara baca
  (romaji, pinyin) serta terjemahan yang bisa dinyalakan atau dimatikan.
  Saat **Save downloaded lyrics as .lrc files** aktif, AppMus menyimpan lirik sinkron di sebelah lagu
  tanpa menimpa file yang ada. Salinan cache dibuang setelah waktu, teks dan lapisan lirik cocok
  dengan file yang dibaca kembali. Duplikat lama diperiksa saat lirik dibuka.
- **Tag dan artwork**: editor tag, pencarian di MusicBrainz, cover dari Cover Art Archive, dan keterangan artis dari
  MusicBrainz, Wikidata, dan Wikipedia.
  **Change Artwork** menampilkan resolusi asli, format, dan ukuran file cover sekarang dan cover yang dipilih, supaya
  keduanya bisa dibandingkan sebelum disimpan. Setelah penyimpanan berhasil, semua ukuran cover lama
  di cache lagu itu dibuang dan tampilan yang menggunakannya meminta gambar baru.
  **Change Artwork** juga dapat mengganti cover JPEG/PNG lama yang merusak panjang blok FLAC karena melewati batas 16 MiB,
  jika batas gambar dan struktur file dapat diverifikasi. Pemulihan dilakukan pada salinan sementara tanpa encode ulang
  audio; gambar lain tetap dipertahankan. Setelah artwork diganti atau dihapus, padding FLAC dibuang agar ruang bekas
  cover tidak tertinggal dan ukuran file mengikuti isi barunya. Cover baru yang melebihi batas blok FLAC ditolak sebelum ditulis.
- **Quality Check**: analisis bit depth dan spektrum untuk mendeteksi file hi-res palsu (hasil upsampling) atau file yang
  berasal dari sumber lossy.
- **Library Health**: mencari yang tidak diperlukan lagi di folder musik tanpa mengubah lagu dan artwork-nya: ruang
  kosong (padding) FLAC di atas 64 KB, gambar cover di folder yang semua lagunya sudah punya cover tertanam, file `.lrc`
  yang namanya tidak cocok dengan lagunya (diganti namanya sesuai nomor track), dan file backup atau salinan sementara
  yang tertinggal. Gambar dan file yang dibuang dipindah ke Recycle Bin. Padding dibuang lewat salinan yang dibandingkan
  byte per byte dengan aslinya (selain padding) sebelum menggantikannya.
- **Playlist dan favorit.**

## Kebutuhan

- Windows 10 versi 1809 (build 17763) atau lebih baru. Dikembangkan di Windows 11.
- Visual Studio dengan .NET 10 SDK dan workload pengembangan WinUI (Windows App SDK).

## Menjalankan

1. Buka `MusicPlayer.slnx` di Visual Studio.
2. Jadikan proyek **MusicPlayer** sebagai startup project, pilih profil **MusicPlayer (Package)** dan platform **x64**.
3. Tekan F5.

Aplikasi harus berjalan sebagai package (MSIX), karena database dan pengaturannya disimpan di folder data package. Profil
Unpackaged tidak bisa dipakai.

Tes bisa dijalankan dari Visual Studio atau terminal:

```bash
dotnet test MusicPlayer.Library.Tests
```

```bash
dotnet test MusicPlayer.Audio.Tests
```

## Struktur proyek

| Proyek | Isi |
|---|---|
| `MusicPlayer` | Aplikasi WinUI 3: halaman, kontrol, service (pemutaran, lirik, kontrol media Windows), dan view model. |
| `MusicPlayer.Audio` | Engine audio: decode lewat Media Foundation, output lewat WASAPI (NAudio), negosiasi format exclusive mode, seek, dan gapless. |
| `MusicPlayer.Library` | Library SQLite, scanner, tag (TagLib#), lirik (LRC, LRCLIB), MusicBrainz, Quality Check, dan aturan antrean (`TrackQueue`). |
| `MusicPlayer.AudioLab`, `MusicPlayer.LibraryLab` | Program konsol untuk mencoba engine dan library tanpa UI. |
| `*.Tests` | Tes xUnit untuk Audio dan Library. |

## Data aplikasi

Semua data disimpan di folder data package (`%LOCALAPPDATA%\Packages\<nama package>\LocalState`):

- `library.db`: daftar folder dan lagu, riwayat putar, favorit, playlist, dan hasil Quality Check.
- `Lyrics\` menyimpan teks biasa, hasil yang belum tersimpan sebagai file lokal, serta status pencarian.
- `Logs\crash.log`: error yang membuat aplikasi tertutup.

Lokasi database dan crash log juga ditampilkan di Settings → About.

## Catatan teknis

- **Volume di exclusive mode.** Kalau DAC punya volume hardware, slider mengatur volume DAC itu sendiri, jadi output tetap
  bit-perfect. Kalau tidak, sampelnya dikecilkan secara digital.
- **Seek di file FLAC.** Media Foundation tidak bisa seek dengan tepat di tengah pemutaran untuk FLAC tanpa SEEKTABLE.
  Karena itu setiap seek membuka reader baru di posisi tujuan, sehingga ada jeda hening singkat sebelum suaranya menyusul.
  Jedanya paling lama sekitar 1,5 detik, di dekat akhir file hi-res.
- **Gapless.** Sekitar 10 detik sebelum lagu habis, lagu berikutnya dibuka lebih dulu, lalu menyambung di buffer yang sama
  tanpa perangkat dibuka ulang. Ini hanya berlaku kalau formatnya (sample rate, bit depth, jumlah channel) sama persis
  dengan lagu sekarang, supaya sampelnya tidak diubah. Lagu dengan format lain diputar seperti biasa: perangkat dibuka
  ulang untuk formatnya, jadi ada jeda singkat. Repeat One juga menyambung tanpa jeda.
- **Layanan online** (LRCLIB, MusicBrainz, Cover Art Archive, Wikidata, Wikipedia) hanya dihubungi saat fiturnya dipakai.
  Tanpa internet, pemutaran tetap berjalan normal.
