# AppMus · Pembacaan sampul 3E.3

29 Desember 2026 · Windows x64 · basis `90643cd` ([PR #42](https://github.com/pitryan/MusicPlayer/pull/42)) · [pengukuran sebelumnya](ReleaseValidation.md#scroll-recently-added) · [prosedur profiling](Profiling.md)

Setelah perubahan pembaca sampul FLAC, **alokasi terkelola selama scroll berkurang 99,61%** pada gabungan dua uji tiga putaran di Recently Added (411 album). Total jeda GC turun sekitar **93%**. CPU saat scroll dan working set (WS) akhir masih lebih tinggi di kedua proses. Angka alokasi menjumlahkan byte sepanjang pengujian dan tidak menunjukkan berapa banyak RAM yang dipakai bersamaan.

## Jalur baca

- [FlacArtwork](../MusicPlayer.Library/FlacArtwork.cs) memeriksa batas metadata dengan pemeriksa blok milik editor. Pilih `FrontCover` pertama, atau gambar pertama bila tidak ada sampul depan. Lewati isi gambar lainnya.
- [CoverArt](../MusicPlayer.Library/CoverArt.cs) mempertahankan API `TryRead` untuk pemanggil yang membutuhkan array. `TryCopyTo` menyalin isi blok terpilih dalam potongan hingga 256 KiB dengan buffer yang digunakan ulang. TagLib tetap menangani format lain, FLAC berawalan ID3, blok yang tidak lolos validasi dan FLAC tanpa gambar native. Urutan pencarian gambar folder tetap sama.
- [CoverImageLoader](../MusicPlayer/Services/CoverImageLoader.cs) mengisi stream WinUI di thread latar sebelum decode pada lebar yang diminta. Gambar terkompresi tetap menempati stream selama pemuatan. Batas cache bitmap tetap 256 entri dan estimasi 64 MiB piksel, dengan empat pemuatan paralel. Tidak ada cache baru di disk.

## Ketepatan gambar

Bandingkan hasil `TryRead` sebelum perubahan dengan `TryRead` dan `TryCopyTo` sesudah perubahan, memakai urutan path yang sama dari salinan database. Cocokkan SHA-256 dari byte gambar atau hasil tanpa gambar untuk tiap lagu. Kedua jalur cocok **916/916**, termasuk 11 tanpa gambar. Koleksi berisi 901 FLAC, 9 MP3, 5 WAV dan 1 AAC. File musik dibuka hanya untuk dibaca. Pengujian penulisan memakai salinan berkas uji.

Pada 901 FLAC, `TryRead` mengalokasikan 5.074.167.920 → 707.934.448 byte, termasuk 703.549.856 byte data gambar. Dalam pengukuran terpisah, 408 dari 411 path sumber album adalah FLAC. Setelah pemanasan, tiap putaran `TryCopyTo` mengalirkan 310.321.869 byte gambar ke satu `MemoryStream` 5 MiB yang dipakai ulang. Empat putaran masing-masing mengalokasikan sekitar 2,42 MB di thread pemanggil (`GC.GetAllocatedBytesForCurrentThread`). Pengukuran ini mengecualikan pembuatan stream tujuan dan decode WinUI.

## Recently Added di WinUI

Paket Release x64 tanpa debugger, jendela 1400 × 900, satu proses baru per baris. Tunggu 30 detik saat jeda. Ulangi tiga kali gerakan 0 → 100 → 0% per 4 poin setiap 300 ms, diselingi istirahat 12 detik. Semua 153 posisi per proses tercapai. Proses kedua 3E.2 juga sempat memutar audio selama 30 detik sebelum kembali dijeda. Semua uji 3E.3 tetap dijeda.

| Versi | Alokasi (MB) | GC Gen 2 | Jeda GC (ms) | CPU rata-rata | WS awal (MiB) | WS setelah istirahat 1 / 2 / 3 (MiB) | Puncak WS (MiB) | Privat akhir (MiB) |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| 3E.2 #1 | 10.476,18 | 501 | 3.176 | 5,02% | 253,90 | 348,46 / 328,84 / 329,50 | 571,80 | 252,18 |
| 3E.2 #2 | 10.475,17 | 532 | 3.368 | 4,94% | 258,31 | 330,14 / 337,43 / 331,87 | 520,53 | 251,04 |
| Uji 64 KiB | 72,27 | 24 | 452 | 5,68% | 237,37 | 424,30 / 332,56 / 347,00 | 498,65 | 266,06 |
| 256 KiB #1 | 40,29 | 14 | 230 | 5,56% | 235,54 | 445,73 / 489,98 / 361,21 | 589,26 | 280,71 |
| 256 KiB #2 | 41,41 | 15 | 224 | 5,50% | 235,77 | 447,44 / 342,71 / 378,73 | 581,17 | 299,22 |

Jumlahkan hanya interval scroll dari penghitung `System.Runtime` per detik untuk alokasi (MB desimal), koleksi dan jeda GC. CPU dihitung dari rerata ketiga putaran dengan bobot sama, dinormalisasi terhadap 20 prosesor logis. WS dan memori privat berasal dari pencatatan proses terpisah, termasuk akhir waktu istirahat. Pengujian ini tidak mengukur frame yang terlewat.

Buffer 256 KiB dipilih karena mengurangi jumlah penulisan untuk sampul besar. Dibanding uji awal 64 KiB, kedua proses menghasilkan lebih sedikit alokasi dan jeda GC dengan WS akhir lebih tinggi. Uji awal memakai pool bersama, versi akhir memakai pool khusus dengan hingga empat buffer per kelas ukuran. Perbedaan hasil tidak dapat dikaitkan hanya dengan ukuran potongan.

## Enam putaran di proses tambahan

Ulangi gerakan yang sama enam kali dengan buffer 256 KiB. Seluruh 306 posisi tercapai. WS setelah tiap istirahat berturut-turut 427,54 → 390,62 → 486,65 → 469,76 → 422,77 → 383,32 MiB, dengan puncak selama pengukuran 532,64 MiB. Selama scroll tercatat 82,71 MB alokasi, 27 GC Gen 2 dan 427 ms jeda GC. WS tidak terus naik selama enam putaran. Hasil ini belum membuktikan kestabilan sesi berjam-jam.

Bandingkan cuplikan grid 885 × 410 piksel di posisi awal proses 256 KiB pertama dan saat kembali ke atas sesudah putaran keenam di proses tambahan. Tiga sampul utuh yang terlihat tetap sama secara visual. Dari 362.850 piksel, 2.577 berbeda dengan selisih maksimum 1 dari 255 per kanal RGB. Pemeriksaan tampilan terbatas pada area ini. Pemeriksaan 916 lagu di atas membandingkan data gambar sebelum decode.

## Verifikasi dan keputusan

[Kelompok tes sampul](../MusicPlayer.Library.Tests/CoverArtTests.cs) mencakup pilihan gambar depan, gambar lintas batas buffer, awalan ID3, perubahan tag dan gambar folder, metadata terpotong, MP3, M4A, pelepasan file saat penulisan gagal, serta batas alokasi untuk gambar di atas 1 MiB.

- Library Release 565 dan Audio ScanPlayback 98 lulus, total 663 tes unik. Audio Release 88 juga lulus dan sudah termasuk dalam 98 tersebut. Seluruh 13 kasus pembacaan log pemutaran lulus.
- Build x64 Release, Debug dan ScanPlayback berhasil. Masing-masing melaporkan 25 peringatan lama (`CS8602` dan `CsWinRT1032`). Seluruh 257 file paket Release cocok dengan resep build.

Pertahankan pembaca baru untuk FLAC. Dibanding 3E.2, CPU saat scroll naik sekitar 0,55 poin persentase dan WS akhir setelah tiga putaran bertambah 32–47 MiB. Ukur siklus hidup bitmap dan stream WinUI bila pemakaian memori menjadi prioritas berikutnya. Sampel ini belum menguji koleksi yang mayoritas memakai format selain FLAC.

Tahap 3 masih terbuka. Uji dengar transisi lagu saat scan dan saat kembali dari tray tetap terpisah dari pengukuran sampul dalam keadaan jeda.
