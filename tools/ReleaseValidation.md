# AppMus · Uji Release x64 3E.2

28 Desember 2026, Windows x64 · `640cc1c` ([PR #41](https://github.com/pitryan/MusicPlayer/pull/41)) · [audit 3E.1](PerformanceAudit.md) · [prosedur pengukuran](Profiling.md)

**Prioritas sebelum menutup tahap 3 adalah biaya membaca sampul saat scroll.** Setelah tiga putaran, working set kembali ke sekitar 330 MiB di dua proses. Namun, dalam setiap proses ketiga putaran itu menghasilkan sekitar 10,48 GB alokasi sementara dan lebih dari tiga detik jeda GC kumulatif. Jejak alokasi menunjukkan jalur pembacaan sampul sebagai sumber utama.

Uji memakai paket Release x64 tanpa debugger dan koleksi lokal 916 lagu. Seluruh 257 file muatan sesuai dengan resep build akhir. Angka CPU dinormalisasi terhadap 20 prosesor logis. GPU adalah rata-rata engine proses tersibuk pada tiap sampel valid. WS berarti working set. Memori dinyatakan dalam MiB, kecuali alokasi kumulatif dalam GB desimal.

## Satu jam pemutaran

Pengamatan pukul 21.30–22.30 WIB selesai dalam 3.600,42 detik dengan 3.459 sampel proses. Dari 719 sampel kontrol media, 709 berstatus Playing dan 10 Paused. Jarak terpanjang antarsampel media 5,05 detik. Sebelum pengamatan, posisi lagu bergerak dari 46,4 ke 56,7 lalu 61,9 detik saat jendela disembunyikan dan ditampilkan kembali. AppMus saat itu melaporkan Hi-Res dan mode eksklusif. Volume dan perangkat dibiarkan seperti semula.

| Bagian sesi | Sampel media / proses | CPU | GPU | WS akhir | Privat awal → akhir | Handle awal → akhir |
|---|---:|---:|---:|---:|---:|---:|
| Tray, Playing | 220 / 1.062 | 0,57% | 0,13% | 402,29 | 311,56 → 325,51 | 1.965 → 1.952 |
| Jendela terlihat, termasuk jeda | 499 / 2.392 | 1,41% | 3,11% | 470,56 | 335,20 → 454,47 | 1.962 → 2.335 |

- Bagian tray berlangsung 18 menit 20 detik dari sampel pertama sampai terakhir. Pada **5 dari 5** posisi yang kembali mendekati nol di akhir lagu, durasi baru sudah muncul pada sampel pertama dan sama saat posisi bergerak lagi. Pada log 3A, 10 dari 10 masih menampilkan durasi lama. Tidak ada GC Gen 2 pada bagian tray 3E.2.
- Jendela terlihat lagi pada menit 18 lewat 25 detik. Jeda sekitar 50 detik terjadi di bagian ini. Memori privat sempat mencapai 587,62 MiB. Aktivitas yang berbeda membuat angka itu tidak cocok untuk menilai pertumbuhan memori tray.
- Kedua log disejajarkan dengan waktu mulai masing-masing. Lima sampel proses di luar batas sampel media tiap bagian hanya masuk statistik keseluruhan. [Pembaca log](Read-AppMusPlayback.ps1) menghitung kandidat pergantian di tray, termasuk saat posisi pertama terulang. Kontrol media tidak mengukur putus suara singkat atau keluaran fisik DAC.

## Scan sambil memutar lagu

Tiga rangkaian menjalankan 15, 15, dan 25 scan dari Settings. Semua 55 selesai dengan 916 file tetap, tanpa penambahan, perubahan atau penghapusan. Pada scan pertama sesi masih dijeda. Sesudah seek mendekati akhir lagu, ketiga pergantian berjalan otomatis. Posisi lagu baru bergerak lagi dan durasinya diperbarui.

Dua pergantian teramati sesudah scan terakhir, satu di antara dua scan. **Belum ada bukti dari sesi nyata bahwa perpindahan tepat saat scanner aktif bebas gangguan audio.** Bukti pergantian di dalam interval scan tetap berasal dari uji 3D.10 dengan WAV hening dalam shared mode.

## MiniPlayer dan fullscreen

Satu FLAC lokal dengan lirik bertanda waktu. Tiap mode putar diukur sekitar 30 detik, mode jeda sekitar 15 detik. Posisi lirik diambil dari persentase gulir UI Automation.

| Tampilan | Ukuran | CPU | GPU | Posisi lirik |
|---|---|---:|---:|---|
| MiniPlayer ringkas | 380 × 147 | 1,53% | 4,06% | Panel tertutup |
| MiniPlayer dengan lirik | 380 × 512 | 1,54% | 3,47% | 13,12% → 27,54% |
| Fullscreen dengan lirik | 1920 × 1080 | 2,14% | 12,09% | 27,63% → 46,05% |
| Fullscreen dijeda | 1920 × 1080 | 0,03% | 0,00% | 7,89% → 7,89% |
| Fullscreen tanpa lirik | 1920 × 1080 | 1,85% | 12,95% | Panel tertutup |

MiniPlayer kembali ke tinggi 147 piksel setelah antrean ditutup dan sesudah kembali dari fullscreen. Seek saat dijeda dari 103,94 ke 23 detik menggeser lirik dari 46,05% ke 7,89%. Setelah dilanjutkan, pemutaran mencapai 55,82 detik sebelum dijeda kembali. GPU MiniPlayer ringkas memakai 28 dari 29 sampel. Segmen lagu berbeda antarbaris, sehingga selisih GPU belum mengisolasi biaya panel lirik.

### Retensi setelah 30 penutupan

Enam putaran saat jeda. Setiap putaran membuka dan menutup MiniPlayer, membuka dan menutup fullscreen, lalu berpindah MiniPlayer → fullscreen → MiniPlayer → jendela utama. Setelah tiap putaran hanya satu jendela utama terlihat. Memori privat bergerak dari 285,45 ke 313,96 MiB lalu 305,51 MiB setelah istirahat 12 detik. Handle bergerak dari 1.897 ke 2.108 setelah istirahat.

| Pengambilan heap dengan GC paksa | MiniPlayer | Fullscreen | Panel lirik |
|---|---:|---:|---:|
| 1 | 2 | 1 | 3 |
| 2 | 1 | 1 | 2 |
| 3 | 0 | 0 | 0 |
| 4 | 0 | 0 | 0 |

Setelah pengambilan keempat tersisa satu MainWindow, 1.878 handle dan 285,02 MiB memori privat. Objek dapat dilepas. Waktu yang dibutuhkan untuk pelepasan alami belum terukur karena pengambilan heap memicu GC.

## Scroll Recently Added

Dua proses baru, 1400 × 900. WS awal diukur setelah 30 detik jeda. Pada proses kedua ada interval 30 detik antara perintah Play dan Pause. Setiap putaran melewati 51 posisi dari 0 ke 100% lalu kembali ke 0%, langkah 4 poin tiap 300 ms dan istirahat 12 detik. Seluruh 306 posisi tercapai. Tes ini mengukur navigasi grid, tanpa pemeriksaan visual setiap sampul.

| Proses | WS awal | WS akhir setelah istirahat 1 / 2 / 3 | Puncak WS | Privat akhir | Alokasi tiga putaran | Gen 2 selama scroll | Jeda GC selama scroll |
|---|---:|---:|---:|---:|---:|---:|---:|
| 1 | 253,90 | 348,46 / 328,84 / 329,50 | 571,80 | 252,18 | 10,476 GB | 501 | 3,176 detik |
| 2 | 258,31 | 330,14 / 337,43 / 331,87 | 520,53 | 251,04 | 10,475 GB | 532 | 3,368 detik |

WS akhir 3A sebesar 764,50 MiB menjadi pembanding historis. Pada 3E.2, seluruh rekaman penghitung proses kedua, termasuk waktu di luar scroll, mencatat 10,485 GB alokasi, 533 GC Gen 2 dan total jeda 3,377 detik. Penghitung runtime memakai interval satu detik dan berakhir saat istirahat terakhir. WS, privat dan handle diambil dari log proses terpisah yang mencakup seluruh waktu istirahat.

### Sumber alokasi

Satu putaran tambahan saat jeda direkam terpisah dengan EventPipe selama 23 detik. Seluruh 4.365 kejadian GCAllocationTick memiliki stack dan tidak ada kejadian hilang. Dari sekitar 3,32 GB estimasi byte sampel, **99,85%** melewati `CoverArt` atau `CoverImageLoader`. Sekitar 2,85 GB di antaranya juga melewati TagLib. Tiga sumber alokasi array byte terbesar adalah `TagLib.File.ReadBlock`, `TagLib.ByteVector.ToString` dan `TagLib.ByteVector.Mid` (masing-masing sekitar 0,92 GB).

Batas cache gambar menahan jumlah bitmap yang tetap hidup. Saat gambar perlu dibaca ulang, [CoverArt.ReadEmbedded](../MusicPlayer.Library/CoverArt.cs) masih membuka tag dan mengambil byte gambar sebelum [CoverImageLoader](../MusicPlayer/Services/CoverImageLoader.cs) mengatur lebar decode. Biaya membaca tag ini tidak terwakili oleh uji 3B.2 yang memakai PNG sintetis.

## Startup dan pembukaan panel

A memakai `8076a9b` sebelum optimasi startup. B memakai `640cc1c`. Keduanya Release x64 dengan profil penerbitan lokal yang sama, sesi dijeda di 62,22 detik dan antrean tidak berubah. Satu seri awal terputus saat validasi aktivasi dan dikeluarkan. Seri lengkap berurutan AB BA AB BA AB BA dengan 12 proses. Pasangan pertama untuk pemanasan. Median per versi dan median selisih lima pasangan dihitung terpisah, dalam ms.

| Pengukuran | A | B | Median B − A per pasangan |
|---|---:|---:|---:|
| Tombol Play siap | 2.125 | 1.896 | −229 |
| Playing Next pertama | 284 | 298 | −4 |
| Playing Next ulang | 132 | 132 | −6 |
| Lirik pertama | 191 | 215 | +13 |
| Lirik ulang | 127 | 118 | −14 |

Play siap lebih cepat pada kelima pasangan. Selisih pembukaan awal Playing Next berkisar −14 sampai +53 ms dan tiga pasangan lebih cepat pada B. Kenaikan 45,5 ms di 3C.3 tidak konsisten di seri ini. Polling Play tiap 50 ms dan panel tiap 20 ms, ditambah waktu respons UI Automation.

## Keputusan

Pertahankan perbaikan retensi dan sinkronisasi durasi. Untuk putaran optimasi berikutnya, bandingkan jalur baca sampul dengan batas cache yang sama. Ukur kembali alokasi, GC dan WS sesudah tiga putaran. Periksa juga ketepatan sampul setelah edit tag, penggantian gambar folder, serta scroll bolak-balik. Pisahkan uji dengar pada batas lagu dari verifikasi angka kontrol media sebelum keputusan akhir tahap 3.
