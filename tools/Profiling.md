# Profiling AppMus di Windows

Jalankan dari root repo dengan PowerShell 7. Gunakan MusicPlayer (Package) Release x64 tanpa debugger. Tutup proses build sebelum mengambil sampel. Skrip hanya membaca proses yang dipilih dan penghitung GPU Windows.

```powershell
Get-Process MusicPlayer | Format-List Id,Path
$app = Get-Process MusicPlayer
./tools/Measure-AppMus.ps1 -ProcessId $app.Id -Scenario paused -Seconds 60
```

Ganti nama skenario setiap kali kondisi berubah. Tunggu beberapa detik setelah berpindah tampilan. Catat ukuran jendela, skala layar, format file dan perangkat audio secara terpisah. Nama skenario berasal dari penguji. Skrip tidak membaca judul lagu atau mengubah pemutaran.

| Skenario | Kondisi |
| --- | --- |
| paused | Recently Added dalam keadaan jeda |
| playback | Halaman dan ukuran jendela sama, lagu diputar |
| albums | Gulir daftar album dengan jarak dan durasi yang sama, ulangi saat cache sudah terisi |
| mini | MiniPlayer dengan panel tertutup |
| lyrics | Fullscreen dengan lirik sinkron |
| tray | Pastikan musik tetap berjalan setelah jendela disembunyikan |
| soak | Pemutaran 3.600–7.200 detik pada mode yang sama |

Hasil CSV dan ringkasan JSON tersimpan di `MusicPlayer/obj/profiles` yang diabaikan Git. Pastikan `Complete` bernilai benar. Untuk perbandingan, ulangi minimal tiga kali dengan kondisi sama. Bedakan peluncuran pertama dari peluncuran setelah cache sistem terisi.

- `CpuPct` memakai selisih waktu CPU proses dibagi durasi sampel dan jumlah prosesor logis. Angka 100 berarti seluruh kapasitas CPU.
- `WorkingSetMiB` mengukur memori fisik proses, termasuk halaman yang dibagikan. `PrivateMiB` mengukur memori privat yang dialokasikan. Jangan menjumlahkan keduanya.
- `GpuBusiestEnginePct` adalah utilisasi tertinggi di antara engine GPU proses yang terdeteksi per sampel. Nilai kosong berarti tidak ada pengukuran. Gunakan `-NoGpu` bila penghitung lokal tidak tersedia.
- Sampel diambil kira-kira sekali per detik. Mean adalah rata-rata sampel. P95 memakai peringkat terdekat ke atas. Satu sampel tidak mewakili satu frame.
- Ukur startup secara terpisah sejak aktivasi paket hingga kontrol Play/Pause tersedia. Gunakan pelacakan frame untuk menilai kelancaran, dan pengukuran heap jika penggunaan memori terus naik setelah beban yang sama diulang.

## Mengulang uji scroll Recently Added

Buka proses baru dan mulai di posisi teratas dalam keadaan jeda. Ukur kondisi awal selama 30 detik. Jika menguji playback, putar selama 30 detik dan jeda lagi sebelum menggulir.

1. Mulai sampel 18 detik. Setelah satu detik, gunakan UI Automation ScrollPattern pada AlbumGrid. Naikkan persentase vertikal dari 0 ke 100 dengan langkah 4 poin setiap 300 ms, lalu kembali ke 0 dengan langkah yang sama.
2. Periksa posisi akhir dan ukur lagi selama 12 detik tanpa interaksi.
3. Ulangi dua kali pada proses yang sama. Bandingkan puncak saat scroll dan nilai terakhir setelah jeda. Ulangi seluruh rangkaian pada proses baru untuk memeriksa konsistensi.

AlbumItem menyimpan Cover dan CoverCache juga menyimpan referensi gambar. Periksa keduanya saat menelusuri retensi dengan heap profiler. Kenaikan working set saja belum membuktikan kebocoran.
