# AppMus · Validasi pemutaran dan stabilitas 3E.5

29 Desember 2026 · Windows x64 · `f793c06` ([PR #44](https://github.com/pitryan/MusicPlayer/pull/44)) · [Prosedur pengukuran](Profiling.md) · [Uji 3E.2](ReleaseValidation.md) · [Bitmap WinUI 3E.4](BitmapMemory.md)

**Rekomendasi 3E.5 — tahap 3 siap ditutup setelah perubahan ini digabung.** Tidak ada gangguan pemutaran yang bisa diulang atau sesi yang hilang pada pengujian ini. Kenaikan memori di akhir sesi perlu dipantau pada pemakaian lebih lama.

Uji memakai paket Release x64 tanpa debugger dan koleksi lokal 916 lagu. Seluruh 257 file sesuai dengan resep build. Satu aktivasi memulihkan sesi dalam keadaan dijeda pada detik ke-18. Tombol Play siap dalam 1.160 ms dengan pemeriksaan tiap 50 ms. Pengaturan Exclusive aktif. Volume dan perangkat tidak diubah. Mode keluaran aktual tiap lagu tidak diukur.

## Uji dengar dan kontrol media

Pendengar melaporkan suara normal pada **tiga pergantian lagu** di tengah rangkaian scan dan **tiga kali masuk dan kembali dari tray**. Selama kedua rangkaian, semua sampel kontrol media Windows berstatus Playing.

| Urutan format | Durasi lama → baru (detik) | Scan selesai | Posisi awal → akhir pengamatan lagu baru (detik) |
|---|---:|---:|---:|
| MP3 → FLAC | 326,04 → 226 | 17 | 0,10 → 5,30 |
| FLAC → WAV | 226 → 157,50 | 38 | 0,10 → 5,20 |
| WAV → FLAC | 157,50 → 180 | 12 | 0,10 → 5,30 |

Tiap rangkaian dimulai dengan scan dari Settings, dilanjutkan seek ke 8,5 detik sebelum akhir lagu dan scan berulang di sekitar pergantian otomatis. Seluruh 67 scan melaporkan 916 file tetap tanpa penambahan, perubahan atau penghapusan. Durasi baru pertama kali terbaca saat tombol scan sudah aktif kembali, sesudah rangkaian scan, dan sebelum pemanggilan scan berikutnya. Waktu persis perpindahan audio relatif terhadap pekerjaan scanner belum bisa ditentukan dari UI.

Saat jendela utama disembunyikan lalu dipulihkan dari tray, proses dan jendela tetap sama. Posisi sebelum, selama, dan sesudah disembunyikan bergerak dari 40,6 → 45,7 → 55,9 detik, lalu 55,9 → 61,0 → 71,2 dan 71,2 → 76,4 → 81,6 detik.

### Perbandingan PCM selama pembacaan tag

Uji terpisah di memori memakai tiga pasangan FLAC stereo 44,1 kHz 16-bit dari antrean lokal yang difilter menurut format. Untuk tiap pasangan, `LibraryScanner.Scan` membaca 916 file tanpa kesalahan ke basis data sementara yang kosong. Program uji memakai `MediaFoundationReader` dengan `RepositionInRead = false` dan mengantrekan sumber kedua melalui `PcmOutputProvider.ReplaceNext`.

Setelah laporan `ReadingTags` pertama, program membaca 21 blok berukuran 10 ms per pasangan dengan batas lagu di tengah blok keempat. Ketiga perpindahan memicu `NextStarted` tepat sekali, 35,1–48,1 ms setelah laporan pertama dan setidaknya 523 ms sebelum laporan terakhir. **Semua 63 blok** (111.132 byte) sama persis dengan ekor lagu pertama dan awal lagu kedua yang didekode terpisah. Perbandingan ini memeriksa urutan data sebelum perangkat audio. Ketepatan waktu keluaran fisik dan perpindahan lintas format berada di luar pengukuran PCM ini.

## MiniPlayer dan fullscreen

MiniPlayer berubah dari 380 × 147 menjadi 380 × 512 saat antrean dibuka, lalu kembali ke 380 × 147 setelah ditutup. Pada MP3 pertama tanpa lirik bertanda waktu, skrip berhenti saat kontrol lirik fullscreen tidak tersedia. Aplikasi tetap berjalan. Pengukuran gulir diulang dengan FLAC berdurasi 180 detik dan LRC lokal.

| Tampilan | Ukuran | Pengamatan | Persentase gulir lirik |
|---|---|---:|---:|
| MiniPlayer dengan lirik | 380 × 512 | 20 detik | 10,88 → 22,52 |
| Fullscreen dengan lirik | 1920 × 1080 | 20 detik | 22,13 → 34,42 |
| Fullscreen dijeda sesudah seek | 1920 × 1080 | 10 detik | 4,91 → 4,91 |
| Fullscreen sesudah pemutaran dilanjutkan | 1920 × 1080 | 12 detik | Panel ditutup |

Saat dijeda, seek dari 67,7 ke 15 detik menggeser lirik dari 34,42% ke 4,91%. Setelah keluar dari fullscreen, tinggi MiniPlayer kembali ke 147 piksel. Saat kembali ke jendela utama 1400 × 900, status Playing dan posisi 30,5 detik. Persentase gulir dari UI Automation menunjukkan pergerakan panel. Ketepatan waktu tiap baris lirik belum diukur.

## Satu jam di tray

Pukul 14.14–15.14 WIB, proses yang sama tetap berjalan selama 3.600,19 detik. **719 dari 719 sampel** menunjukkan Playing dengan jendela tersembunyi. Pada **18 dari 18** posisi yang kembali ke awal setelah mendekati akhir lagu, durasi baru terlihat sejak sampel pertama dan terkonfirmasi saat posisi maju. Tidak ada posisi atau durasi yang hilang, posisi melewati durasi, atau lompatan maju di atas 12 detik. Jarak terpanjang antarsampel media 5,059 detik. Posisi dan durasi tetap sama paling lama 5,031 detik. Pencatatan ini tidak mendeteksi semua gangguan audio yang lebih pendek dari interval sampel.

Ada 3.485 sampel proses dengan jarak maksimum 1,084 detik. CPU rata-rata 0,483% dari 20 prosesor logis dan GPU rata-rata 0,13% pada engine tersibuk tiap sampel. Selama beberapa menit awal, pengujian PCM beserta tiga scan terpisah dan tes otomatis berjalan di proses lain pada mesin yang sama. Angka berikut adalah median per sepuluh menit untuk proses AppMus.

| Menit | Sampel | Working set (MiB) | Privat (MiB) | Handle | Thread |
|---|---:|---:|---:|---:|---:|
| 0–10 | 580 | 279,14 | 209,09 | 1.979 | 66 |
| 10–20 | 581 | 222,41 | 209,93 | 1.990 | 66 |
| 20–30 | 579 | 233,81 | 208,32 | 1.955 | 65 |
| 30–40 | 582 | 233,02 | 207,68 | 1.949 | 66 |
| 40–50 | 581 | 247,10 | 219,97 | 1.948 | 65 |
| 50–60 | 582 | 250,18 | 221,96 | 1.957 | 65 |

Working set bergerak dari 306,31 ke 262,51 MiB, dengan puncak 321,02 MiB. Jumlah handle turun dari 2.231 ke 1.938. Memori privat naik dari 209,52 ke 235,10 MiB (+25,58 MiB) dan sempat mencapai 252,54 MiB pada menit keempat. Median dua interval terakhir lebih tinggi daripada empat interval pertama.

Penghitung .NET mencatat sekitar 500 MB alokasi kumulatif, delapan GC Gen 2 dan total jeda GC sekitar 522 ms. Memori yang dialokasikan GC (`committed_size`) naik dari 20,36 ke 47,36 MiB. GC Gen 2 terakhir dalam sesi terjadi pukul 14.52.59 WIB. Saat itu heap objek besar (LOH) 13,80 MiB dan pada akhir jam pengukuran 28,31 MiB. Nilai ini mencakup ruang yang bisa dilepas saat GC berikutnya.

Pada pengamatan terpisah pukul 15.15.59–15.17.58 WIB, memori privat bergerak dari 232,43 ke 231,42 MiB dalam 116 sampel. Tidak ada GC Gen 2 selama dua menit itu. LOH masih 28,31 MiB. Tidak ada GC yang dipaksakan selama pengujian. Untuk menilai kemungkinan kebocoran, bandingkan memori privat dan LOH segera setelah beberapa GC Gen 2 alami pada sesi yang lebih panjang. Satu kenaikan pada akhir sesi belum menunjukkan pertumbuhan yang terus berulang.

## Pemeriksaan regresi

- 572 tes Library Release dan 98 tes Audio ScanPlayback lulus, total 670 tes unik. Ke-88 tes Audio Release juga lulus dalam eksekusi terpisah.
- [Pembaca log](Read-AppMusPlayback.ps1) lulus [18 kasus sintetis](tests/Read-AppMusPlayback.Tests.ps1). Lima kasus baru memeriksa batas 12 detik, beberapa rentang termasuk akhir log, perubahan durasi, jeda antarbagian dan data tidak valid.
- Pembacaan ulang log 3E.2 mempertahankan lima pergantian dengan durasi langsung diperbarui. Posisi dan durasi tetap sama paling lama 5,03 detik selama pemutaran di tray, di bawah ambang 12 detik.
