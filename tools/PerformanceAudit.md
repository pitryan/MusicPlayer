# AppMus · Audit performa 3E.1

28 Desember 2026 · Windows x64 · acuan akhir `255fe34` ([3D.10, PR #40](https://github.com/pitryan/MusicPlayer/pull/40))

**AppMus siap masuk uji pemakaian 3E.2.** Scanner versi akhir lebih cepat pada 16 dari 16 pasangan pengukuran koleksi lokal. Perbaikan retensi jendela, cache sampul dan beban GPU juga terlihat dalam uji terkontrol. Dua biaya yang perlu diperiksa saat pemakaian biasa adalah pembukaan pertama Playing Next dan pemuatan ulang sampul saat menggulir bolak-balik.

Audit ini menghitung ulang hasil lokal 3A–3D dan menjalankan ulang perbandingan scanner. Hanya bagian scanner yang membandingkan langsung dengan build akhir di atas. Angka WinUI berasal dari versi dan kondisi yang tercantum di setiap bagian. Data mentah perangkat dan koleksi tetap lokal.

**Verifikasi 3E.1.** Lulus 654 tes unik (556 Library dan 98 Audio termasuk 88 tes standar). Build x64 Debug, Release dan ScanPlayback berhasil dengan 25 peringatan per konfigurasi seperti pada 3D.10.

## Scan koleksi pada versi awal dan akhir

A memakai `MusicPlayer.Library` dari `2cac3cc` (3D.1, sebelum optimasi). B memakai `255fe34` (3D.10). Kedua versi memakai biner LibraryLab yang sama dari B, Release net10.0, dengan satu DLL library yang ditukar. Kode scanner B sama dengan 3D.4. Pengukuran mencakup kerja scanner sampai penyimpanan. Waktu membuka proses dan menyalin database di luar pengukuran.

| Seri | Median A → B (ms) | Penurunan waktu per pasangan | Alokasi A → B (byte/scan) | Penurunan alokasi |
|---|---:|---:|---:|---:|
| 916 lagu, tanpa perubahan | 58,203 → 41,136 | 26,4% | 1.455.416 → 1.139.712 | 21,7% |
| 916 lagu, urutan dibalik | 20,626 → 16,072 | 21,2% | 1.455.416 → 1.139.712 | 21,7% |
| FLAC saja · impor | 126,019 → 106,579 | 19,4% | 19.703.408 → 19.527.700 | 0,9% |
| FLAC saja · tanpa perubahan | 38,239 → 15,700 | 59,2% | 1.402.736 → 1.161.216 | 17,2% |
| FLAC saja · campuran | 36,615 → 12,302 | 68,3% | 1.797.384 → 1.555.704 | 13,4% |
| FLAC saja · periksa ulang | 30,404 → 7,777 | 76,0% | 1.402.256 → 1.161.008 | 17,2% |
| FLAC + lirik dan sampul · impor | 133,061 → 106,313 | 19,8% | 19.942.328 → 19.527.788 | 2,0% |
| FLAC + lirik dan sampul · tanpa perubahan | 40,657 → 15,690 | 62,0% | 1.641.136 → 1.161.216 | 29,2% |
| FLAC + lirik dan sampul · campuran | 40,092 → 12,428 | 70,3% | 2.035.624 → 1.555.768 | 23,6% |
| FLAC + lirik dan sampul · periksa ulang | 33,412 → 7,981 | 77,1% | 1.640.724 → 1.160.896 | 29,2% |

Pada seri lokal pertama, waktu kedua versi turun tajam mulai pasangan keenam. Penyebabnya belum diketahui. Semua pasangan tetap dihitung. Pada seri kedua, penurunan waktu berkisar 19,6–27,2% dan penghematan alokasi tetap 315.704 byte per scan. Ini penghematan alokasi sementara. Besar RAM proses setelah scan perlu diukur terpisah.

### Cara memeriksa hasil

1. Gunakan [panduan scan](Profiling.md#waktu-scan-library). Seri `local` dan `confirm` memakai `--profile-rescan` saat AppMus tertutup. Setiap proses menggunakan salinan sementara database, membaca folder koleksi dan memvalidasi 916 entri tanpa perubahan. Hash database asli dan sesi sama sebelum dan sesudah masing-masing seri.
2. Seri `plain` memakai `--profile-scan` dengan 1.000 salinan FLAC kecil di 100 folder. Seri `sidecars` menambah `--sidecars` dengan 1.000 LRC dan 100 berkas sampul kosong. Setiap putaran mengimpor, memindai tanpa perubahan, menambah/mengubah/menghapus masing-masing 10 file (980 tetap), lalu memeriksa ulang. Ini mengukur penelusuran folder tanpa biaya menampilkan gambar.
3. Jalankan 16 proses per seri dengan urutan `AB BA AB BA BA AB BA AB`, dibalik menjadi `BA AB BA AB AB BA AB BA` untuk `confirm`. Dari 960 scan di 64 proses, semua hitungan file sesuai. Sisihkan putaran 0 di tiap proses dan fase. Tersisa 800 scan untuk analisis.
4. [CSV ringkasan](measurements/3E1-scans.csv) memuat median putaran 1–5 per proses untuk `TotalMs` dan `AllocatedBytes`. Kelompokkan menurut `Series` dan `Phase`. Kolom A dan B di tabel adalah median masing-masing dari delapan proses. Untuk persentase, hitung `100 × (A − B) / A` per pasangan berurutan lalu ambil median delapan nilai. Rumus ini menjaga perbandingan tetap dekat dalam waktu. Keempat fase dalam satu proses berbagi kondisi mesin.

### Yang berubah sepanjang 3D

- **3D.1–3D.4.** Pada uji awal 3D.2, waktu scan ulang 1.000 FLAC turun dari 36,593 ke 15,170 ms. Uji 3D.3 pada 916 lagu menemukan alokasi naik dari 1.455.416 ke 1.543.048 byte. Versi 3D.4 menurunkannya ke 1.139.712 byte (−26,1% terhadap 3D.3). Pengukuran baru di atas memakai acuan 3D.1 sehingga penurunannya 21,7%.
- **3D.5.** Masing-masing versi diuji dengan empat proses, 500 scan per proses. Dari 3D.3 ke 3D.4, GC Gen 0 selama pemindaian turun dari 50 ke 25 per proses, Gen 1/2 tetap nol di luar GC paksa. Heap hidup 3D.4 sesudah GC tetap 618.064 byte pada 26 titik per proses. Memori privat masih bergerak dari sekitar 20,85 ke 24,97 MiB. Uji ini hanya mencakup LibraryLab.
- **3D.6–3D.7.** Notifikasi scan ulang 1.000 file turun dari 8 ke 4. Saat antrean UI sengaja ditahan, 551 laporan menghasilkan satu pembaruan tampilan. Pada tiga uji WinUI terpisah, kembali dari Recently Added ke Settings saat membaca tag 4.000 file memerlukan 110–118 ms. Jeda terbesar antarpanggilan rendering 8,7–14,5 ms per uji. Angka ini mengukur callback aplikasi.

## Pemutaran selama scan

Hasil historis WinUI dengan WAV hening, perangkat dalam shared mode dan database sementara. Selang diukur antarbacaan provider PCM, termasuk yang melewati batas scan.

| Uji | Hasil | Selang terbesar |
|---|---|---:|
| 3D.8 · impor 4.000 file | 5/5 proses, 237/237 permintaan PCM penuh saat scan | 18,48 ms |
| 3D.9 · perubahan otomatis berulang | 30/30 scan, 9.357 bacaan penuh selama 93,58 detik termasuk waktu tunggu. 97 di antaranya saat scan aktif | 20,83 ms |
| 3D.10 · pergantian gapless | 5/5 proses, masing-masing satu transisi saat scan dan posisi lagu kedua maju. 258/258 bacaan penuh, 249.600 byte | 25,86 ms |

Selang 25,86 ms diikuti pasokan 20 ms PCM. Log membuktikan jumlah data decoder yang diserahkan ke provider. Untuk menilai ada tidaknya gangguan yang terdengar, perlu uji dengar terpisah. Belum ada pengukuran keluaran fisik atau exclusive mode di seri ini. Pengulangan 3D.9 saat build lain berjalan hanya dipakai untuk memeriksa fungsi.

## Acuan pemakaian nyata 3A

Release x64 dengan koleksi lokal, 20 prosesor logis. CPU dinormalisasi terhadap kapasitas mesin, GPU memakai engine proses tersibuk pada tiap sampel. Angka CPU dan GPU adalah rata-rata. Working set (WS) dan memori privat menggunakan MiB.

| Skenario | CPU | GPU | WS rata-rata |
|---|---:|---:|---:|
| Recently Added, jeda, 1400 × 900 | 0,22% | 0,24% | 268,11 |
| Putar di jendela utama | 1,02% | 1,73% | 269,68 |
| MiniPlayer ringkas, 380 × 147 | 1,30% | 2,04% | 777,36 |
| MiniPlayer dengan lirik, 380 × 512 | 1,28% | 2,10% | 787,70 |
| Fullscreen dengan lirik, 1920 × 1080 | 1,25% | 15,09% | 803,06 |
| Fullscreen tanpa lirik, 1920 × 1080 | 1,41% | 14,60% | 307,12 |
| Tray saja, sekitar 35 menit | 0,77% | 0,13% | 268,49 |

- **Urutan aktivitas berpengaruh.** Sebelum menggulir 411 album, WS akhir 267,28 MiB. Setelah tiga putaran pergi-pulang dan jeda 12 detik per putaran, WS akhir berturut-turut 727,62, 761,90 dan 764,50 MiB. Memori privat akhir naik dari 192,03 ke 686,84 MiB. MiniPlayer dan fullscreen diukur sesudahnya. Ketika WS turun pada uji fullscreen kedua, memori privat rata-rata tetap sekitar 740 MiB.
- **Pengamatan satu jam.** Dari 719 sampel media, 716 berstatus Playing dan tiga Paused. Jendela kembali terlihat sekitar menit ke-35. Selama bagian tray, memori privat bergerak dari 707,09 ke 707,02 MiB. Bagian interaktif berakhir di 1.171,73 MiB. Mencampur keduanya akan mengaburkan biaya interaksi.
- **GC.** Sampel terpisah saat jeda di tray sebelum pengambilan heap mencatat alokasi 0,027 MiB/detik, Gen 0/1/2 sebanyak 1/0/0 dan jeda GC 4,41 ms. Heap managed, WS dan memori privat mengukur hal berbeda. Belum ada uji satu jam dengan urutan identik pada build akhir.

## Jendela, sampul dan fullscreen 3B

Pengukuran sebelum → sesudah di bawah berasal dari aplikasi uji terisolasi. Bandingkan angka dalam tiap baris. Pengukuran 3A di atas menggunakan jendela terlihat dan audio nyata.

| Uji terkontrol | Hasil | Hal yang perlu diperiksa |
|---|---|---|
| 3B.1 · 30 penutupan, referensi lemah setelah GC paksa | MiniPlayer / fullscreen / panel lirik yang masih hidup turun dari 18 / 12 / 30 ke 0 / 0 / 0. Kenaikan memori privat turun dari 84 ke 48 MiB | Jumlah handle masih bertambah 231, sebelumnya 763. Periksa apakah pertumbuhan berhenti setelah pemanasan |
| 3B.2 · 411 jalur gambar sintetis, grid ditutup dan GC dipaksa | Bitmap hidup 411 → 129, memori privat 261 → 150 MiB, WS 313 → 200 MiB | Total decode sampai penutupan naik dari 412 ke 2.169. Cache membatasi perkiraan piksel ke 64 MiB atau 256 entri. Periksa jeda scroll dan gambar yang terlambat |
| 3B.3 · fullscreen simulasi, lirik sinkron | GPU 26,11% → 14,85%, CPU 1,85% → 0,70% | Periksa sorotan lirik saat bermain, seek dan jeda |
| 3B.3 · tanpa lirik | GPU 25,97% → 14,12%, CPU 1,42% → 0,41% | Periksa kelancaran gerak latar |
| 3B.3 · jeda dengan lirik | GPU 27,40% → 0,00% pada 16 sampel akhir | Periksa animasi kembali berjalan setelah resume |

Pada 3B.3, DWM menyembunyikan jendela 1920 × 1080 dengan host XAML tetap aktif. Tiga pengulangan tiap kondisi menggunakan jam simulasi dan gambar sintetis. Angka ini belum mengukur FPS yang dilihat pengguna.

## Kontrol media dan startup 3C

**3C.1.** Pada 3A, durasi lama masih terlihat pada sampel awal 10/10 pergantian lagu di tray. Durasi baru terlihat ketika posisi berikutnya bergerak. Pada 3C.1, 10/10 sudah benar di sampel awal sesuai pembaruan berikutnya dan metadata file (selisih di bawah satu detik). Satu pergantian alami, sembilan diawali seek mendekati akhir. Interval sampel berbeda. Pemantauan 3C.1 selama sekitar 141 detik mencatat CPU 1,20% dan GPU 0,13%. Durasi ini terlalu singkat untuk menilai tren satu jam.

**3C.2–3C.3.** Dua aktivasi awal 3A memerlukan 4.342 dan 5.936 ms. Median empat pengulangan 3C.2 adalah 1.234 ms. Kondisi awal berbeda. Untuk menilai perubahan startup gunakan seri berpasangan 3C.3 berikut. Angka adalah median empat proses setelah menyisihkan pembukaan pertama tiap versi, dalam ms. Seri terputus dikeluarkan.

| Seri 3C.3 | Play terlihat dan aktif | Sisa tunggu SQLite | Inisialisasi XAML |
|---|---:|---:|---:|
| Sesi tersimpan | 2.679,5 → 2.350 | 240,75 → 12,69 | 225,92 → 171,83 |
| Sesi kosong | 1.460 → 1.441,5 | 96,24 → 1,11 | 79,74 → 73,63 |
| Konfirmasi tersimpan | 1.692 → 1.703 | 93,15 → 1,78 | 123,53 → 110,93 |
| Interaksi, urutan dibalik | 1.361,5 → 1.277,5 | 103,33 → 1,43 | 104,82 → 88,59 |

Membuka SQLite lebih awal mengurangi sisa waktu tunggu di semua seri. Waktu sampai Play aktif masih bervariasi. Selisih 11 ms pada konfirmasi lebih kecil dari jeda pemeriksaan 50 ms. Pengukuran berakhir saat tombol aktif, sebelum pengguna memutar audio.

**Panel kanan.** Pada seri interaksi, median pembukaan pertama Playing Next naik 288,5 → 334 ms (+45,5 ms). Pembukaan ulang 167 → 165 ms. Lirik pertama 207,5 → 211,5 ms, berikutnya 134,5 → 136,5 ms. Pemeriksaan tiap 20 ms. Ulangi pembukaan pertama di proses baru untuk memisahkan biaya pembuatan panel dari variasi antarproses.

## Prioritas 3E.2

Gunakan [prosedur pengukuran](Profiling.md) pada paket Release x64 tanpa debugger. Catat versi, ukuran koleksi, ukuran jendela, mode audio dan aktivitas lain. Pisahkan putaran pertama, sesi setelah pemanasan dan setiap interaksi manual.

1. **Pemutaran nyata.** Dengarkan transisi otomatis saat scan dan saat kembali dari tray. Catat waktu gangguan, perubahan posisi, durasi di kontrol media dan status scan. Periksa MiniPlayer, fullscreen, lirik, seek serta pause/resume. Pisahkan bagian tray tanpa interaksi dari penggunaan aktif dalam sesi panjang.
2. **Retensi dan respons UI.** Ulangi tiga putaran scroll 3A dan siklus buka/tutup 3B.1. Catat WS, privat, handle dan GC saat istirahat, serta sampul kosong atau tersendat. Periksa apakah nilai setelah pemanasan stabil pada siklus berikutnya.
3. **Startup dan panel.** Bandingkan sesi sama dengan urutan versi dibalik. Ukur Play, pembukaan pertama dan pembukaan ulang antrean serta lirik. Bila tambahan waktu antrean terulang, ukur pembuatan panel sebelum mengubah strategi pemuatan.

Tahap 3 masih terbuka. Untuk keputusan penutupan di 3E.3, catat hasil uji nyata, masalah yang bisa diulang dan sisa risiko. Prioritaskan gangguan audio, hilangnya sesi atau pertumbuhan memori yang berulang setelah pemanasan.
