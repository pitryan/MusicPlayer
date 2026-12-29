# AppMus · Memori bitmap WinUI 3E.4

29 Desember 2026 · basis `63e13c3` ([PR #43](https://github.com/pitryan/MusicPlayer/pull/43)) · [pembacaan sampul 3E.3](ArtworkReadPerformance.md) · [prosedur pengukuran](Profiling.md)

## Cara membatasi cache

Sebelumnya setiap sampul album 360 px memakai jatah yang sama, 360 × 360 × 4 byte. Dalam 64 MiB, cache dapat menyimpan 129 sampul walaupun file gambarnya besar. Setelah satu putaran di koleksi asli, dua pemeriksaan heap mendapati 129 entri dan 129 `BitmapImage`. Memori privat masih sekitar 379 MiB setelah pemeriksaan kedua. Jumlah objek sesuai batas lama, tetapi belum menjelaskan biaya setiap gambar di WinUI.

[CoverImageLoader](../MusicPlayer/Services/CoverImageLoader.cs) sekarang membaca panjang stream yang sudah terisi tanpa membuka file lagi. [CoverCache](../MusicPlayer/Services/CoverCache.cs) mengirim panjang itu dan dimensi gambar ke [ArtworkCache](../MusicPlayer.Library/ArtworkCache.cs). Cache menghitung jatah per gambar sebagai berikut.

```text
tinggi = ceil(lebar_decode × tinggi_sumber / lebar_sumber)
jatah  = panjang_stream + 4 × lebar_decode × tinggi
```

Jika dimensi belum tersedia, tinggi disamakan dengan lebar decode. Hasil kosong tetap memakai satu slot dan nol byte. Gambar di atas anggaran tetap bisa ditampilkan tanpa mengosongkan cache. Saat anggaran terlampaui, entri yang paling lama tidak diakses dilepas terlebih dahulu. Batas 256 entri, 64 MiB, empat pemuatan paralel dan lebar decode tetap sama.

Jatah ini perkiraan untuk menentukan gambar yang disimpan. Tampilan aktif, pemuatan berjalan, alokasi native dan GPU punya masa hidup sendiri. Jumlah byte terkompresi digunakan sebagai perkiraan biaya sumber. Pengujian tidak mengisolasi berapa salinan yang disimpan WinUI. Aplikasi tidak memaksa GC, menurunkan resolusi atau menambah cache disk.

## Pemilihan cara hitung

Setiap proses Release x64 dibuka dalam keadaan jeda pada Recently Added, jendela 1400 × 900, koleksi 411 album. Uji singkat memakai pemanasan 6 detik, satu putaran scroll dan istirahat 8 detik. Memori dalam MiB diambil sebelum pemeriksaan heap. WS adalah working set proses.

| Perhitungan | Puncak WS | WS akhir | Privat akhir | Entri cache / bitmap |
|---|---:|---:|---:|---:|
| 3E.3, persegi berdasarkan lebar decode | 508,11 | 458,87 | 380,25 | 129 / 129 |
| Ukuran piksel yang dilaporkan WinUI + sumber | 391,69 | 255,29 | 175,74 | 11 / 11 |
| Rasio pada lebar decode + sumber | 462,08 | 274,25 | 195,21 | 75 / 75 |

Mengalikan langsung kedua dimensi yang dilaporkan WinUI dapat membebankan biaya gambar asli ke thumbnail kecil. Varian itu hanya menyisakan 11 sampul. Perhitungan berdasarkan rasio memberi ruang lebih banyak untuk kembali ke album yang baru dilihat. Jumlah 75 bergantung pada isi koleksi dan urutan akses.

Jumlah objek berasal dari dua pengambilan `dotnet-gcdump` sesudah tiap pengukuran. Pengambilan heap memicu GC sehingga hasilnya dipisahkan dari pengukuran scroll alami. Runtime .NET 10 memakai buffer diagnostik yang bisa kehilangan kejadian. Angka objek menjadi pembanding tambahan terhadap pengukuran proses.

## Scroll Recently Added

Prosedur mengikuti [3E.3](ArtworkReadPerformance.md#recently-added-di-winui). Tiap proses baru dijeda 30 detik. Setiap putaran menempuh 51 posisi dari 0 ke 100% lalu kembali ke 0%, bergerak 4 poin setiap 300 ms, diikuti istirahat 12 detik. Alokasi (MB desimal), jeda GC dan jumlah Gen 2 hanya mencakup interval scroll. CPU adalah rata-rata antarputaran yang dinormalisasi terhadap 20 prosesor logis. Puncak WS diambil dari sampel per detik. WS akhir dan privat akhir diambil setelah istirahat terakhir, sebelum pengambilan heap.

| Versi | Putaran | Puncak WS (MiB) | WS akhir (MiB) | Privat akhir (MiB) | Alokasi (MB) | GC Gen 2 | Jeda GC (ms) | CPU |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| 3E.3 #1 | 3 | 589,26 | 361,21 | 280,71 | 40,29 | 14 | 230 | 5,56% |
| 3E.3 #2 | 3 | 581,17 | 378,73 | 299,22 | 41,41 | 15 | 224 | 5,50% |
| 3E.4 | 3 | 449,66 | 304,53 | 225,02 | 46,02 | 14 | 233 | 4,88% |
| 3E.3 | 6 | 532,64 | 383,32 | 303,98 | 82,71 | 27 | 427 | 4,94% |
| 3E.4 | 6 | 478,89 | 354,06 | 277,31 | 94,98 | 28 | 486 | 5,71% |

Semua 153 dan 306 posisi tercapai. WS setelah tiap istirahat pada uji enam putaran 3E.4 adalah 266,71 → 356,64 → 359,26 → 354,29 → 350,00 → 354,06 MiB. Kedua pengambilan heap setelah tiga putaran dan kedua pengambilan setelah enam putaran masing-masing menunjukkan 75 entri dan 75 bitmap. Satu aktivasi yang gagal memenuhi pemeriksaan waktu mulai dan satu rekaman enam putaran yang terputus sebelum istirahat terakhir dikeluarkan dan diulang.

Setelah kembali ke atas, tiga sampul diperiksa di area grid 885 × 410 piksel terhadap cuplikan 3E.3. Bagian dalam ketiga gambar berbeda paling banyak satu tingkat per kanal RGB pada kedua uji. Pada uji enam putaran, selisih di atas delapan tingkat di luar sampul terbatas pada garis setinggi tiga piksel di bawah judul bagian. Pemeriksaan visual terbatas pada sampel ini.

## Keputusan

Pertahankan perhitungan berdasarkan rasio dan ukuran sumber. Puncak WS turun 132–140 MiB pada uji tiga putaran dan 54 MiB pada uji enam putaran. Setelah enam putaran, WS akhir turun 29 MiB dan memori privat akhir turun 27 MiB.

Ada biaya saat menelusuri seluruh koleksi. Alokasi terkelola selama enam putaran naik sekitar 12,28 MB dan total jeda GC bertambah sekitar 60 ms. CPU naik 0,77 poin persentase pada uji enam putaran tetapi turun pada uji tiga putaran. Cache yang menyimpan lebih sedikit gambar bisa membuat pemuatan ulang lebih sering. Jumlah decode aktual dan frame yang terlewat belum diukur. Hasil satu proses per durasi pada 3E.4 tidak cukup untuk menyimpulkan perubahan CPU yang konsisten atau perilaku sesi berjam-jam.

## Pemeriksaan regresi

- [Tes cache](../MusicPlayer.Library.Tests/ArtworkCacheTests.cs) memeriksa rasio dan pembulatan, sumber terkompresi, batas tepat, urutan akses, gambar kosong, penggantian, dimensi tak tersedia dan angka sangat besar. Hasil baca terlambat tetap tunduk pada aturan invalidasi yang sama.
- Library Release 572 dan Audio ScanPlayback 98 lulus. Total 670 tes unik, termasuk 88 tes Audio Release yang juga dijalankan terpisah. Seluruh 13 kasus log pemutaran lulus.
- `MusicPlayer.LibraryLab --profile-artwork` mensimulasikan 411 gambar tanpa ukuran sumber. Setelah 30 penggantian, menutup tampilan menyisakan 129 objek dan invalidasi melepas semuanya. Ini memeriksa jalur pemuat lama dengan objek sintetis. Angka bitmap WinUI diukur terpisah di atas.
- Build Release, Debug dan ScanPlayback x64 sukses. Masing-masing mencatat 25 peringatan lama (`CS8602` dan `CsWinRT1032`). Semua 257 file paket Release cocok dengan resep build.

Pengujian memakai AppMus tanpa debugger dan tanpa memutar audio. Uji dengar pergantian lagu saat scan atau ketika kembali dari tray masih terpisah dari 3E.4.
