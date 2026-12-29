# Profiling AppMus di Windows

Lihat [audit performa 3E.1](PerformanceAudit.md) untuk hasil 3A–3D dan perbandingan scanner. [Uji Release x64 3E.2](ReleaseValidation.md) mencakup pemutaran lokal, pergantian lagu, retensi jendela dan biaya pembacaan sampul.

[Pengukuran sampul 3E.3](ArtworkReadPerformance.md) membandingkan hasil baca gambar, alokasi, jeda GC, CPU dan memori saat scroll setelah perubahan pembaca FLAC.

[Pengukuran bitmap WinUI 3E.4](BitmapMemory.md) membandingkan cara menghitung jatah gambar di cache, jumlah bitmap yang bertahan dan pemakaian memori saat scroll.

[Validasi pemutaran 3E.5](PlaybackStability.md) mencakup uji dengar saat scan dan perpindahan ke tray, pemeriksaan blok PCM, MiniPlayer, lirik fullscreen dan satu jam pengamatan proses.

Jalankan dari root repo dengan PowerShell 7. Gunakan MusicPlayer (Package) Release x64 tanpa debugger. Tutup proses build sebelum mengambil sampel. Untuk mengukur proses yang sudah berjalan, `Measure-AppMus.ps1` hanya membaca proses yang dipilih dan penghitung GPU Windows.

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
- `GpuBusiestEnginePct` adalah utilisasi tertinggi di antara engine GPU proses yang terdeteksi per sampel. Nilai kosong berarti tidak ada pengukuran valid, termasuk saat angka di luar rentang 0–100. Bandingkan `Count` metrik ini dengan `Samples`. Gunakan `-NoGpu` bila penghitung lokal tidak tersedia.
- Saat membaca CSV, ikuti pemisah desimal lokal mesin uji. Misalnya, pada sistem Indonesia gunakan `[double]::Parse($row.CpuPct, [cultureinfo]'id-ID')` agar `0,73` tidak terbaca sebagai 73.
- Sampel diambil kira-kira sekali per detik. Mean adalah rata-rata sampel. P95 memakai peringkat terdekat ke atas. Satu sampel tidak mewakili satu frame.
- Gunakan pelacakan frame untuk menilai kelancaran dan pengukuran heap jika penggunaan memori terus naik setelah beban yang sama diulang.

## Startup sampai tombol Play/Pause siap

Tutup AppMus lewat **Exit** di tray. Jalankan satu kali per proses baru.

```powershell
./tools/Measure-AppMusStartup.ps1
```

Skrip mengaktifkan paket MusicPlayer yang terdaftar di Windows dan membiarkan jendelanya terbuka.
Skrip menolak proses yang sudah berjalan, termasuk di tray. Skrip tidak menekan Play. Gunakan sesi,
ukuran jendela, dan koleksi yang sama. Pisahkan peluncuran pertama dari minimal tiga pengulangan
berikutnya. Bandingkan median dengan metode aktivasi yang sama. Cache Windows bisa sudah terisi
bahkan pada peluncuran pertama.

Laporan `*-startup.json` ada di `MusicPlayer/obj/profiles`. Ketiga waktu berikut dihitung sejak
panggilan aktivasi paket. Jangan menjumlahkannya.

| Kolom | Titik ukur |
| --- | --- |
| `ActivationReturnedMs` | Windows mengembalikan PID proses yang diaktifkan |
| `WindowDetectedMs` | Handle jendela utama pertama kali terdeteksi |
| `PlayPauseReadyMs` | UI Automation menemukan `PlayPauseButton` aktif, terlihat, dan bernama Play atau Pause |

Antarpemeriksaan ada jeda 50 ms ditambah waktu respons UI Automation. Pengukuran ini tidak
menentukan kapan frame pertama muncul atau kapan audio mulai terdengar. Jika proses keluar
atau melewati batas waktu, skrip tidak menyimpan hasil sukses.

### Rincian internal opsional

Untuk melihat tahap di dalam AppMus, aktifkan properti MSBuild `ProfileStartup=true` saat membangun
dan men-deploy paket pengembangan. Pastikan paket terdaftar memakai hasil build tersebut.
Build saja belum tentu memperbarui salinan yang dijalankan Windows.

```powershell
dotnet build MusicPlayer/MusicPlayer.csproj -c Release -p:Platform=x64 -p:ProfileStartup=true
# Setelah deploy dengan properti yang sama, tutup AppMus lewat Exit.
$run = ./tools/Measure-AppMusStartup.ps1 -IncludeStages | ConvertFrom-Json
$run.Steps | Format-Table Name, StepMs, ElapsedMs
```

Pada build ini, AppMus menulis satu laporan sementara `TempState/appmus-startup.json` per paket,
ditimpa setiap peluncuran. Isinya hanya PID, nama tahap dan waktu. Skrip menunggu hingga lima
detik setelah pengukuran eksternal dan hanya menyertakan data baru dengan PID yang cocok.
Build biasa menghilangkan panggilan profil saat kompilasi.

- `ElapsedMs` dihitung dari `Main` di proses aplikasi. `StepMs` adalah selang sejak penanda sebelumnya.
- Setelah `InstanceRegistered`, proses utama mulai membuka database di thread latar sambil
  menyiapkan WinUI. Selang `OnLaunched` sampai `DatabaseOpened` hanya mengukur sisa waktu tunggu
  hingga database siap digunakan. Pemeriksaan jurnal dan pemulihan sesi tetap menunggu database.
- `ServicesCreated` sampai `SessionStarted` mencakup pemeriksaan aktivasi dan pemulihan sesi.
  Penanda seperti `QueueRestored` hanya muncul bila tahap tersebut dijalankan.
- `SessionStarted` sampai `WindowCreated` mencakup pembuatan jendela, XAML, sidebar dan navigasi awal.
  `RecentlyAddedBound` menandai kembalinya panggilan navigasi. Sampul masih bisa dimuat kemudian.
- `TransportLoaded` dicatat setelah kontrol pertama memperbarui tombol Play/Pause.
  `LowPriorityCallback` berarti dispatcher menjalankan callback prioritas rendah.
  Pekerjaan asinkron seperti pencarian lirik dan scan bisa masih berlangsung.

### Uji regresi startup dan panel kanan

Bandingkan dua build Release x64 dengan konfigurasi profil yang sama. Pastikan DLL dan
`resources.pri` berasal dari build yang sama dalam paket terdaftar. Jalankan versi awal dan
versi baru bergantian. Pisahkan hasil dengan sesi tersimpan dan sesi kosong. Pakai data uji
terpisah untuk sesi kosong supaya antrean pribadi tetap tersimpan.

1. Pulihkan sesi dengan antrean dan posisi di tengah lagu. Segera tekan Play ketika tombol siap.
   Pastikan waktu berlanjut dari posisi tersimpan. Buka juga WAV uji lewat **Open with** saat
   aplikasi tertutup dan periksa bahwa file pilihan yang diputar.
2. Periksa bahwa isi panel belum dibuat ketika jendela baru tampil. Buka Playing Next, pilih
   History, tutup dan buka lagi. Tab yang dipilih harus bertahan. Kembali ke Playing Next dan
   periksa jumlah lagu serta isi daftar. Ulangi setelah antrean berubah selagi panel tertutup.
3. Buka lirik lebih dulu, beralih ke antrean, lalu ganti panel dengan cepat. Pilihan terakhir
   harus terlihat sendiri. Ulangi saat sesi kosong dan tutup aplikasi saat panel masih terbuka.
4. Ukur pembukaan pertama dan pembukaan ulang secara terpisah. Mulai dari panel tertutup.
   Melalui UI Automation, hitung waktu dari pemanggilan `Toggle()` pada `QueueToggle` sampai
   `QueueCountText` terlihat. Tutup panel, tunggu transisi selesai, lalu ulangi. Lakukan hal
   yang sama pada `LyricsToggle` dan `Scroller`. Jeda antarpemeriksaan 20 ms ditambah waktu
   respons UI Automation. Angka ini mengukur kemunculan kontrol. Gambar sampul atau isi
   lirik masih bisa dimuat setelahnya.

## Mengulang uji scroll Recently Added

Buka proses baru dan mulai di posisi teratas dalam keadaan jeda. Ukur kondisi awal selama 30 detik. Jika menguji playback, putar selama 30 detik dan jeda lagi sebelum menggulir.

1. Mulai sampel 18 detik. Setelah satu detik, gunakan UI Automation ScrollPattern pada AlbumGrid. Naikkan persentase vertikal dari 0 ke 100 dengan langkah 4 poin setiap 300 ms, lalu kembali ke 0 dengan langkah yang sama.
2. Periksa posisi akhir dan ukur lagi selama 12 detik tanpa interaksi.
3. Ulangi dua kali pada proses yang sama. Bandingkan puncak saat scroll dan nilai terakhir setelah jeda. Ulangi seluruh rangkaian pada proses baru untuk memeriksa konsistensi.

AlbumItem menyimpan Cover dan CoverCache juga menyimpan referensi gambar. Periksa keduanya saat menelusuri retensi dengan heap profiler. Kenaikan working set saja belum membuktikan kebocoran.

## MiniPlayer dan layar penuh

Gunakan lagu lokal yang liriknya sinkron. Ukur 30 detik untuk setiap mode. Catat ukuran jendela, posisi pemutaran dan persentase gulir lirik di awal dan akhir. Hindari menggulir manual.

1. Di MiniPlayer, tutup panel, buka antrean, lalu buka lirik. Pastikan tingginya kembali ringkas saat panel ditutup.
2. Masuk ke layar penuh, ukur dengan lirik, lalu ukur lagi dengan sampul saja. Kembalikan pilihan panel awal saat selesai.
3. Bandingkan penggunaan GPU pada resolusi yang sama. Untuk mengisolasi biaya panel, ulangi dengan segmen lagu yang sama dan balik urutan pengujian. Catat apakah cache album sudah terisi.

### Gerak latar dan lirik saat jeda

Catat pengaturan animasi dan transparansi Windows. Gunakan sampul berwarna dan judul pendek
agar teks berjalan tidak ikut membebani GPU. Bandingkan kondisi berikut pada monitor yang sama.

1. Ambil sampel saat musik diputar dengan sampul saja, lalu dengan lirik sinkron. Perhatikan gerak
   latar selama satu putaran terpanjang (90 detik). Batas 20 langkah per detik hanya berlaku pada
   sudut lapisan sampul. Pergantian baris, transisi panel dan kontrol tetap mengikuti animasi biasa.
2. Jeda tanpa menutup lirik, tunggu transisi selesai dan ambil sampel lagi. Latar harus diam.
   Geser progres saat jeda dan pastikan sorotan berpindah. Gulir manual dan tunggu empat detik
   hingga baris aktif kembali ke titik fokus.
3. Lanjutkan pemutaran. Periksa latar meneruskan arah dan sudut sebelumnya, termasuk setelah
   menyembunyikan lalu menampilkan jendela. Ganti panel ke antrean dan kembali ke lirik.
4. Ulangi dengan teks tanpa waktu, lagu instrumental dan lagu tanpa sampul. Saat menelusuri
   `LyricsView.OnTick`, hanya lirik sinkron yang diputar di jendela terlihat yang perlu panggilan
   berulang. Periksa juga MiniPlayer dan panel lirik utama setelah keluar dari fullscreen.

## Memantau pemutaran di tray

Aktifkan opsi menutup jendela ke tray. Pastikan antrean atau Autoplay cukup untuk durasi uji. Mulai pemutaran, tutup jendela ke tray, kemudian jalankan perintah ini di PowerShell 7. Pemantau sesi memakai Windows PowerShell 5.1 bawaan Windows untuk mengakses WinRT.

```powershell
$app = Get-Process MusicPlayer
$seconds = 3600
$watch = (Resolve-Path ./tools/Watch-AppMusPlayback.ps1).Path
$job = Start-ThreadJob -ArgumentList $watch,$app.Id,$seconds -ScriptBlock {
    param($script,$processId,$duration)
    powershell.exe -NoProfile -NonInteractive -File $script -ProcessId $processId -Seconds $duration
    if ($LASTEXITCODE) { throw 'Pemantau sesi gagal.' }
}
./tools/Measure-AppMus.ps1 -ProcessId $app.Id -Scenario traySoak -Seconds $seconds
$mediaFile = Receive-Job $job -Wait -AutoRemoveJob -ErrorAction Stop
Import-Csv -LiteralPath $mediaFile | Group-Object Status,HasMainWindow
```

Kedua skrip hanya mengamati. Buka kembali AppMus dan jeda setelah uji. Pemutaran normal dapat menambah riwayat dengar.

- CSV proses ditulis bertahap setiap sekitar satu menit. Ringkasan JSON baru terbit saat skrip selesai. Periksa jarak waktu sampel untuk mendeteksi komputer tidur atau pencatatan yang terputus.
- CSV `*-media.csv` berisi status sesi paket MusicPlayer, posisi, durasi dan keberadaan jendela utama setiap sekitar lima detik. Cocokkan PID dan waktu mulai kedua CSV. `Playing, False` sesuai pemutaran dengan jendela tersembunyi jika tray sudah dikonfirmasi. Cek juga posisi yang maju dan kembali ke awal saat lagu berganti.
- `Missing` berarti sesi tidak ditemukan dan `Unavailable` berarti pembacaan gagal. Status media Windows tidak mendeteksi semua gangguan suara singkat. Periksa memori privat, working set, thread dan handle per interval, termasuk setelah pergantian lagu.
- Pisahkan interval saat jendela kembali terlihat atau musik dijeda. Jangan menganggap perubahan posisi akibat seek atau Next sebagai pergantian otomatis.

### Memeriksa posisi dan durasi di kontrol media Windows

Sesudah pemantauan, ringkas CSV media dengan PowerShell 7. Skrip juga bisa membaca bagian yang sudah ditulis saat uji berlangsung.

```powershell
$summary = ./tools/Read-AppMusPlayback.ps1 -Path $mediaFile | ConvertFrom-Json
$summary | Select-Object * -ExcludeProperty Candidates,UnchangedTrayRuns
$summary.UnchangedTrayRuns | Format-Table
$summary.Candidates | Format-Table
```

Jalankan `./tools/tests/Read-AppMusPlayback.Tests.ps1` untuk memeriksa pembaca log menggunakan CSV sintetis tanpa menjalankan AppMus.

`TrayPlaying` menghitung sampel Playing dengan jendela tersembunyi. `LongestTraySpanMs` adalah rentang antarsampel pertama dan terakhir dalam bagian terpanjang seperti itu. Jendela terlihat, status selain Playing dan jarak antarsampel lebih dari 12 detik (`LongGaps`) memutus bagian. Interval lima detik memungkinkan satu pembacaan berulang.

`LongestUnchangedTrayMs` mengukur berapa lama posisi dan durasi berturut-turut tetap sama dalam bagian tersebut. `UnchangedTrayRuns` mencatat setiap rentang yang melebihi 12 detik, dengan `StartMs` dan `EndMs` sejak awal rekaman. `InvalidTrayTimelines` menghitung sampel tray Playing dengan posisi atau durasi yang hilang, negatif, bukan bilangan bulat atau durasi nol. Sampel ini memutus pemeriksaan posisi dan pergantian lagu, sementara status Playing tetap dihitung. Cocokkan waktu yang ditandai dengan uji dengar karena pembaruan Windows bisa tertunda saat audio tetap berjalan.

Skrip mencari posisi yang mundur dari 12 detik terakhir ke 12 detik pertama selama bagian tersebut. Ia membandingkan durasi sebelum posisi mundur, saat itu, dan pada posisi berbeda berikutnya dalam 12 detik. `Updated` berarti durasi baru langsung terlihat dan terkonfirmasi, `Late` berarti durasi lama masih sempat terlihat. Durasi sama, data terputus atau perubahan yang belum dapat dikonfirmasi masuk `Unclear`. Cocokkan kandidat dengan tindakan pengguna. Seek atau perpindahan manual bisa tampak seperti pergantian otomatis.

Pilih dua lagu dengan durasi berbeda, biarkan Autoplay berganti lagu tanpa seek, lalu bandingkan `DurationMs` sebelum pergantian, saat `PositionMs` pertama kembali mendekati nol, dan saat posisi berikutnya berubah. Durasi seharusnya langsung sesuai lagu baru. Jarak antar-sampel sekitar lima detik membatasi ketelitian pengamatan.

Untuk menguji sinkronisasi tanpa membuka perangkat audio, jalankan tes berikut.

```powershell
dotnet test MusicPlayer.Library.Tests -c Release --filter FullyQualifiedName~MediaControlsSyncTests
```

Tes gapless meniru urutan lama yang mengubah posisi sebelum durasi. Setelah `TimelineUpdated`,
kontrol media harus menerima satu pasangan baru, yaitu posisi 0,2 detik dan durasi 191 detik.
Tidak boleh ada laporan antara yang masih membawa durasi 275 detik. Interval lima detik hanya
berlaku saat posisi maju normal. Coba juga seek pendek saat jeda, Next dan Previous pada lagu
berdurasi sama, serta pergantian A → B → A sebelum sampul pertama selesai dibaca.

## Waktu scan library

Jalankan dari root repo dengan PowerShell 7. Gunakan hasil build Release yang sama untuk ketiga proses.

```powershell
dotnet build MusicPlayer.LibraryLab -c Release
if ($LASTEXITCODE) { throw 'Build LibraryLab gagal.' }
$dir = 'MusicPlayer/obj/profiles'
$null = New-Item -ItemType Directory -Force -Path $dir
$stamp = Get-Date -Format yyyyMMdd-HHmmss
foreach ($i in 1..3) {
    $csv = dotnet MusicPlayer.LibraryLab/bin/Release/net10.0/MusicPlayer.LibraryLab.dll --profile-scan
    if ($LASTEXITCODE -or $csv.Count -ne 25) { throw "Profil scan $i tidak lengkap." }
    $csv | Set-Content -Encoding utf8 -LiteralPath "$dir/scan-$stamp-$i.csv"
}
```

LibraryLab membuat 1.000 salinan FLAC kecil dari data tes di 100 subfolder sementara.
Setiap proses menjalankan enam putaran dengan database baru tiap putaran. Keluarkan putaran
0 sebagai pemanasan, lalu ambil median 15 sampel untuk setiap fase. File yang sama dipakai
kembali antarputaran. Cache Windows tidak dikosongkan. Database AppMus dan LibraryLab
interaktif tidak dibuka. Folder uji dibersihkan saat proses selesai.

| Fase | Operasi | Hasil yang diperiksa |
| --- | --- | --- |
| initial | Impor ke database kosong | 1.000 baru |
| unchanged | Scan ulang tanpa perubahan | 1.000 tetap |
| mixed | Ganti 10 file dengan tag lain dan ganti nama 10 file lain | 10 baru, 10 diperbarui, 10 terhapus, 980 tetap |
| recheck | Scan ulang setelah perubahan tersimpan | 1.000 tetap |

Proses gagal bila ada kesalahan baca, folder tidak tersedia, jumlah tidak sesuai atau
judul yang diperbarui tidak cocok. Gunakan CSV hanya setelah proses berhasil.

- `PrepareMs` mencakup pembersihan lagu di luar folder library dan pembacaan data file dari SQLite.
- `FindMs` mencakup pencarian file dan perbandingan ukuran serta waktu modifikasi.
- `TagsMs` mengukur waktu hingga seluruh pekerja pembaca tag selesai, termasuk persiapan meski tidak ada tag baru.
- `SaveMs` mencakup penulisan, penghapusan dan penghitungan hasil scan.
- `TotalMs` adalah waktu scanner tanpa pembuatan data uji, pembuatan database, pemeriksaan hasil atau pembaruan UI.
- `AllocatedBytes` menghitung alokasi managed seluruh proses selama scan. Angka ini tidak mengukur sisa RAM setelah GC.

Untuk membandingkan kontribusi tiap tahap, hitung persentase per baris sebelum mengambil median.
Hasil pada file kecil ini perlu diuji kembali sebelum diterapkan ke koleksi besar dengan artwork tertanam.

### Membandingkan dua cara membaca metadata file

Bangun LibraryLab Release sebelum dan sesudah perubahan ke dua folder output terpisah
dengan `dotnet build MusicPlayer.LibraryLab -c Release -o MusicPlayer.LibraryLab/obj/3D2-before`
dan opsi `-o MusicPlayer.LibraryLab/obj/3D2-after` untuk versi baru. Jalankan DLL di masing-masing
folder dengan `--profile-scan` dalam urutan A B B A A B B A. Simpan CSV per proses.
Setelah mengecualikan putaran 0 dari setiap proses, bandingkan median 20 sampel per versi
untuk setiap skenario. Periksa `FindMs`, `TotalMs` dan `AllocatedBytes` secara terpisah.

Scanner memakai ukuran dan waktu modifikasi dari hasil enumerasi folder Windows. Uji bahwa
perubahan ukuran saja atau waktu saja tetap memicu pembacaan tag dan ID lagu tetap sama.
Periksa juga filter file tersembunyi, file sistem, subfolder, file terkunci, drive yang
tidak tersedia, dan penyimpanan tag ketika scan berjalan.

```powershell
dotnet test MusicPlayer.Library.Tests -c Release --filter 'FullyQualifiedName~LibraryScannerTests|FullyQualifiedName~AudioFilesTests'
```

### Alokasi saat folder juga berisi lirik dan sampul

Bandingkan dua susunan folder dengan build Release yang sama. Perintah kedua menambahkan
1.000 file pendamping `.lrc` dan 100 `cover.jpg` kosong sebelum pengukuran. Jumlah lagu,
perubahan tag dan pergantian nama tetap sama. Tujuannya mengukur biaya menyaring nama
file di direktori, tanpa mengukur pembacaan isi lirik atau gambar.

```powershell
dotnet run --project MusicPlayer.LibraryLab -c Release --no-build -- --profile-scan
dotnet run --project MusicPlayer.LibraryLab -c Release --no-build -- --profile-scan --sidecars
```

Untuk perbandingan A/B gunakan LibraryLab yang sudah mengenali `--sidecars` pada kedua
versi. Ganti hanya DLL library yang diuji. Jalankan urutan A B B A A B B A untuk setiap
susunan folder dan bandingkan median `AllocatedBytes` serta `TotalMs` pada fase `unchanged`.
Gunakan `--profile-rescan` secara terpisah untuk menguji dampaknya pada koleksi lokal.
Penurunan alokasi per scan tidak menunjukkan berapa banyak RAM yang bertahan setelah GC.

### Validasi scan ulang pada koleksi lokal

Gunakan database AppMus milik sendiri yang sudah selesai dipindai. Tutup aplikasi lewat
**Exit** di tray. Jangan menghapus file jurnal SQLite untuk memaksa pengukuran.
Hindari mengubah folder atau tag selama pengujian.

```powershell
$package = Get-AppxPackage -Name '9a5b825c-e934-41c7-86c7-11a5fa36bfb3'
if (!$package -or (Get-Process MusicPlayer -ErrorAction SilentlyContinue)) {
    throw 'Pastikan AppMus terpasang dan sudah ditutup.'
}
$db = Join-Path $env:LOCALAPPDATA "Packages/$($package.PackageFamilyName)/LocalState/library.db"
dotnet build MusicPlayer.LibraryLab -c Release
if ($LASTEXITCODE) { throw 'Build LibraryLab gagal.' }
$csv = dotnet MusicPlayer.LibraryLab/bin/Release/net10.0/MusicPlayer.LibraryLab.dll --profile-rescan $db
if ($LASTEXITCODE -or $csv.Count -ne 7) { throw 'Pengukuran tidak lengkap.' }
$csv | ConvertFrom-Csv | Where-Object Round -ne 0 | Format-Table
```

LibraryLab membuka sumber hanya untuk dibaca. SQLite bekerja pada salinan sementara yang
dibersihkan saat pengujian selesai. Folder sumber tetap menunjuk ke koleksi asli. Jangan
memakai database dari orang lain. Tidak ada perubahan tag atau pemutaran musik.

Sebelum dan sesudah enam scan, LibraryLab memeriksa path, ukuran dan waktu modifikasi
dengan membaca informasi tiap file secara terpisah. CSV hanya diterbitkan jika koleksi
cocok dan keenam hasil tidak memuat perubahan, kegagalan baca atau folder yang hilang.
Pemeriksaan di luar pengukuran ini menghangatkan cache sistem. Angka hanya berlaku untuk
scan ulang koleksi stabil, tanpa impor, pembacaan tag baru atau kerja UI.

Untuk perbandingan A/B, gunakan dua salinan output Release LibraryLab yang sama dan ganti
`MusicPlayer.Library.dll` di tiap salinan dengan build Release dari revisi yang diuji.
Keduanya harus mendukung `Scan(out ScanTimings)`. Jalankan urutan A B B A A B B A seperti
di atas. Pisahkan putaran 0 di tiap proses dan pastikan `Unchanged` sama di semua laporan.
Bandingkan hash database dan file sesi sebelum dan sesudah rangkaian uji.

### Retensi memori setelah scan berulang

Gunakan prasyarat dan variabel `$db` pada bagian sebelumnya. Jalankan di proses LibraryLab
tersendiri. Mode ini sengaja memaksa GC dan tidak dipakai untuk mengukur kecepatan scan.

```powershell
$dll = 'MusicPlayer.LibraryLab/bin/Release/net10.0/MusicPlayer.LibraryLab.dll'
$csv = dotnet $dll --profile-rescan $db --retention
if ($LASTEXITCODE -or $csv.Count -ne 27) { throw 'Profil retensi tidak lengkap.' }
$dir = 'MusicPlayer/obj/profiles'
$null = New-Item -ItemType Directory -Force -Path $dir
$csv | Set-Content -Encoding utf8 -LiteralPath "$dir/retention-$(Get-Date -Format yyyyMMdd-HHmmss-fff).csv"
$csv | ConvertFrom-Csv | Format-Table
```

Setiap proses mengerjakan 10 scan pemanasan. Baris 0 merekam acuan sesudah pemanasan.
Berikutnya ada 25 kelompok berisi 20 scan tanpa perubahan. Setiap titik ukur memaksa
GC penuh, menunggu finalizer, lalu memaksa GC penuh lagi. Semua hasil disimpan dalam
array berukuran tetap sampai pengukuran selesai. Pemeriksaan koleksi dan perlindungan
database sama dengan `--profile-rescan` biasa.

- `Scans` menghitung scan kumulatif setelah pemanasan. `Unchanged` adalah jumlah lagu per scan.
- `BatchAllocatedBytes` dan `Gen0`, `Gen1`, `Gen2` hanya mencakup kelompok terakhir.
  Jumlah GC tidak memasukkan GC paksa di titik ukur. Bagi jumlah alokasi seluruh kelompok
  dengan 500 untuk memperoleh rata-rata per scan.
- `LiveHeapBytes` memperkirakan ukuran objek managed yang bertahan dari ukuran heap
  dikurangi fragmentasi pada GC penuh terakhir. `CommittedBytes` adalah memori yang
  dialokasikan sistem untuk heap GC, termasuk kapasitas yang sedang tidak terisi.
- `PrivateBytes`, `WorkingSetBytes` dan `Handles` adalah sampel memori privat, RAM fisik,
  dan jumlah handle proses. Ketiganya juga mencakup runtime dan SQLite.

Bandingkan dua versi dengan urutan A B B A A B B A dan LibraryLab yang sama.
Periksa perubahan tiap proses dari acuan ke 500 scan serta tren beberapa kelompok terakhir.
Lonjakan sementara pada working set saja tidak membuktikan kebocoran. Uji ini tidak
mencakup jendela WinUI, playback, cache artwork, atau perilaku GC alami dalam sesi panjang.

### Antrean progres scan di UI

```powershell
dotnet test MusicPlayer.Library.Tests -c Release --filter FullyQualifiedName~ScanProgressReporterTests
```

Tes menahan antrean UI selama simulasi 10.000 file. Setelah 50 laporan pencarian dan 500
laporan pembacaan tag paralel, hanya boleh ada satu callback tertunda. Saat dijalankan,
callback harus menampilkan 10.000/10.000. Tahap Saving yang dikirim sesudahnya tetap muncul.
Tes lain memeriksa urutan laporan dan callback yang tersisa saat scan berakhir.

### Pemulihan sesi dan antrean lokal (4A.1–4A.3)

Jalankan dari root repo pada desktop Windows. Profil WinUI ini membuat database, berkas sesi dan dua WAV hening
di folder sementara. Ia mengganti nama folder untuk menyimulasikan drive yang belum tersambung. Layanan pemutar
uji memakai ID perangkat fiktif. Pembacaan PCM dilakukan langsung dari decoder tanpa membuka DAC.

```powershell
dotnet build MusicPlayer/MusicPlayer.csproj -c ScanPlayback -p:Platform=x64 -p:Optimize=true -r win-x64
if ($LASTEXITCODE) { throw 'Build gagal' }
$dir = (Resolve-Path 'MusicPlayer/bin/x64/ScanPlayback/net10.0-windows10.0.19041.0/win-x64').Path
$run = Start-Process -FilePath "$dir/MusicPlayer.exe" -ArgumentList '--offline-session' -WorkingDirectory $dir -WindowStyle Hidden -PassThru -Wait
$log = Get-Content "$dir/scan-playback.log" -ErrorAction Stop
$log
if ($run.ExitCode -ne 0 -or $log[0] -ne "Process $($run.Id), 2 files" -or $log[-1] -ne 'PASS') {
    throw 'Periksa hasil pemulihan sesi'
}
```

Sebelum perbaikan, penyimpanan pertama saat folder hilang mengubah 3:42 menjadi 0:00. Uji mengulang pemulihan
dan penyimpanan dengan dua instance layanan baru dalam satu proses. Periksa posisi, Previous, urutan asli dua
entri duplikat dan penanda Autoplay setelah scan serta percobaan Play yang gagal. Setelah folder kembali, Play
harus menempatkan decoder di 3:42. Membaca 100 ms PCM lalu membuka ulang sesi harus menghasilkan posisi
3:42,100 dalam keadaan dijeda. Memilih lagu lain saat file lama hilang harus memulai lagu baru dari nol.

Pada bagian 4A.2, folder kembali tersedia. Scan mengeluarkan satu lagu yang sudah tidak ada dari database.
Uji memulihkan sesi lama, menyimpan hasilnya, lalu membuka sesi itu lagi. Kedua pemulihan harus menampilkan
lagu pengganti dalam keadaan dijeda di 0:00. Dari dua entri duplikat, satu menjadi lagu sekarang dan satu
tetap di Playing Next. Previous harus tetap sama dan riwayat dengar tetap kosong. Tes ini tidak mengukur
keluaran fisik perangkat.

Bagian 4A.3 memakai `FileOpener` dengan file di luar folder library. Aktivasi file baru melewati sesi lama.
Tambahkan satu lagu library dan satu duplikat file luar ke Playing Next. Ketika sesi dipulihkan, posisi
harus 0:42 dalam keadaan dijeda dengan kedua entri tetap berurutan. Setelah file luar dipindah, hanya lagu
library yang tersisa dan siap dari 0:00. Jumlah lagu dalam database harus tetap satu.

Daftar opsional `external` di JSON versi 1 menandai file luar untuk Previous, lagu sekarang dan Playing Next.
AppMus tetap memakai data library bila file sudah diimpor. Hanya file audio dengan path absolut yang muncul
di sesi dan memiliki penanda yang dibaca ulang dari disk. Path UNC dan perangkat Windows dilewati. Sesi lama
tanpa penanda tetap memakai pencarian database. Uji memakai pemanggilan layanan di dalam proses WinUI.
Aktivasi Explorer dan gerakan drag-and-drop pada desktop tidak disimulasikan.

Untuk memeriksa pembacaan file, sesi dan aturan antrean tanpa membuka WinUI, jalankan
`dotnet test MusicPlayer.Library.Tests -c Release --filter "FullyQualifiedName~AudioFilesTests|FullyQualifiedName~PlaybackSessionTests|FullyQualifiedName~TrackQueueTests|FullyQualifiedName~FileActivationTests"`.

### Pemulihan antrean besar dan pilihan dari Explorer (4A.4)

Gunakan hasil build ScanPlayback di atas. Jalankan profil satu per satu karena keduanya menulis log yang sama.

```powershell
$dir = (Resolve-Path 'MusicPlayer/bin/x64/ScanPlayback/net10.0-windows10.0.19041.0/win-x64').Path
$run = Start-Process -FilePath "$dir/MusicPlayer.exe" -ArgumentList '--large-session' -WorkingDirectory $dir -WindowStyle Hidden -PassThru -Wait
$log = Get-Content "$dir/scan-playback.log" -ErrorAction Stop
$log
if ($run.ExitCode -ne 0 -or $log[0] -ne "Process $($run.Id), 4000 files" -or $log[-1] -ne 'PASS') {
    throw 'Periksa pemulihan antrean besar dan pilihan file'
}
```

Profil membuat 3.999 WAV hening di luar library dan satu WAV di library. Tiga pengukuran mencakup
`SessionService.StartAsync` dari pembacaan JSON hingga penerapan antrean. Pembuatan file, peluncuran
aplikasi, waktu tunggu akhir seek dan penyimpanan ulang berada di luar pengukuran. Bandingkan median
tiga baris `Large` dengan konfigurasi dan mesin yang sama. Hasil bisa berubah sesuai beban disk dan cache.

Setiap putaran harus kembali dijeda di detik kedua. Profil memeriksa tag, Previous, duplikat,
urutan shuffle, Autoplay dan prioritas data library. Pada putaran pertama satu path tambahan yang
hilang harus dilewati. Setelah disimpan, antrean tetap sama pada dua putaran berikutnya.

Selanjutnya profil mengirim pilihan file saat layanan memulihkan sesi. Pilihan itu harus mengganti
sesi lama di posisi nol. Uji terakhir membuka folder besar, menambahkan lagu, lalu segera mengganti
pilihan dan menambahkan dua lagu lain. Hanya lagu pilihan terakhir dan dua tambahan baru yang boleh
tersisa, sesuai urutan permintaan. Riwayat tetap kosong dan database tetap berisi satu lagu. Uji ini
memanggil layanan aktivasi dan pembuka file langsung dengan perangkat fiktif, tanpa interaksi desktop.

### Scan sambil memutar audio di jendela AppMus

Jalankan dari root repo di Windows dengan desktop aktif dan perangkat audio default tersedia.
Konfigurasi `ScanPlayback` membuat aplikasi WinUI terpisah tanpa memasang paket. Database, sesi,
dan 4.000 WAV pendek dibuat di folder sementara. Pengaturan hanya berlaku selama proses uji.
Jendela akan berpindah halaman dan menutup sendiri. Biarkan jendelanya terbuka selama tes.

```powershell
dotnet build MusicPlayer/MusicPlayer.csproj -c ScanPlayback -p:Platform=x64 -p:Optimize=true -r win-x64
if ($LASTEXITCODE) { throw 'Build gagal' }
$dir = (Resolve-Path 'MusicPlayer/bin/x64/ScanPlayback/net10.0-windows10.0.19041.0/win-x64').Path
$run = Start-Process -FilePath "$dir/MusicPlayer.exe" -WorkingDirectory $dir -WindowStyle Hidden -PassThru -Wait
$log = Get-Content "$dir/scan-playback.log" -ErrorAction Stop
$log
if ($run.ExitCode -ne 0 -or $log[0] -notlike "Process $($run.Id),*" -or $log[-1] -ne 'PASS') {
    throw 'Periksa hasil uji scan dan playback'
}
```

Alat memutar WAV hening melalui shared mode, menekan **Rescan library**, membuka Recently Added,
lalu kembali ke Settings saat scan masih aktif. Scan otomatis saat startup dimatikan untuk pengujian ini.
Tes memeriksa tombol, daftar folder, indikator progres, status terbaru, posisi audio dan jumlah lagu.
Jika scan selesai sebelum Settings terbuka kembali, pengujian gagal karena perpindahan halaman
selama scan belum teruji.

Log mencatat waktu navigasi dan selang terpanjang antarpanggilan `CompositionTarget.Rendering`
setelah kembali. Angka tersebut bergantung pada desktop, animasi dan penjadwalan Windows.

#### Pasokan PCM saat scan

Build `ScanPlayback` juga mencatat jumlah byte yang diminta dari `PcmOutputProvider` dan yang
terisi dari decoder dalam format output. WAV hening tetap dihitung sebagai data. Hening yang
ditambahkan saat pause, seek atau akhir lagu tidak dihitung. Pencatatan hanya menyimpan ukuran
dan waktu di memori. Build Debug dan Release tidak menyertakan pencatat ini.

Bandingkan baris `Settings idle` (sekitar satu detik sebelum scan) dengan `Scanning` (selama
`LibraryScanState.IsRunning`). Tes gagal jika perangkat berganti provider, jendela ukur tidak
memiliki bacaan yang cukup, atau ada permintaan yang tidak sepenuhnya dipenuhi dari decoder.

- Durasi PCM dihitung dari jumlah byte dan format output. Nilainya dapat berbeda dari waktu
  pengamatan karena batas pengukuran jatuh di antara dua permintaan buffer.
- Selang terpanjang mencakup interval yang melintasi awal dan akhir pengamatan. Log juga
  menampilkan durasi data yang disuplai pada bacaan setelah jeda itu. Bacaan tepat setelah
  pengamatan dipakai untuk mengukur selang terakhir dan dikecualikan dari total byte.
- Data ini hanya mencakup sisi penyedia PCM. Gangguan setelah mixer Windows, suara yang
  terdengar di perangkat, dan exclusive mode perlu diuji terpisah.

Jalankan tes khusus konfigurasi ini tanpa membuka perangkat audio untuk menguji pencatatan
pada pergantian lagu, konversi bit depth, pause, seek, akhir file dan permintaan berukuran berbeda.

```powershell
dotnet test MusicPlayer.Audio.Tests -c ScanPlayback -p:Optimize=true --filter FullyQualifiedName~ScanPlaybackTests
```

#### Pergantian lagu gapless saat scan

Setelah build di atas, jalankan profil dengan `--gapless-scan` saja. Mode ini memakai antrean
dua WAV hening dengan format sama (48 kHz, 16-bit, mono). Sekitar 250 ms sebelum lagu pertama
berakhir, aplikasi menekan **Rescan library** dan menjalankan navigasi yang sama dengan mode
singkat. Kedua lagu berada di luar folder berisi 4.000 file yang dipindai.

```powershell
$dir = (Resolve-Path 'MusicPlayer/bin/x64/ScanPlayback/net10.0-windows10.0.19041.0/win-x64').Path
$run = Start-Process -FilePath "$dir/MusicPlayer.exe" -WorkingDirectory $dir -WindowStyle Hidden -PassThru -Wait -ArgumentList '--gapless-scan'
$log = Get-Content "$dir/scan-playback.log" -ErrorAction Stop
$log
if ($run.ExitCode -ne 0 -or $log[0] -notlike "Process $($run.Id),*" -or $log[-1] -ne 'PASS') {
    throw 'Periksa hasil uji gapless selama scan'
}
```

Baris `Scanning` harus mencatat tepat satu pergantian. Penanda berasal dari bacaan PCM yang
beralih ke decoder kedua, termasuk jika pergantian terjadi di tengah buffer. Bacaan setelah
scan hanya dipakai untuk menghitung selang terakhir. Jika scan selesai terlalu cepat dan
pergantian terjadi di luar pengamatan, tes gagal karena skenarionya belum tercakup.

Posisi kumulatif menambahkan durasi lagu pertama begitu decoder beralih. Tes juga memeriksa
bahwa provider tetap sama, semua permintaan PCM terisi, antrean menunjuk lagu kedua dan
posisinya terus maju. Hasil ini terbatas pada shared mode di sisi penyedia PCM.

#### Scan otomatis berulang dalam satu sesi

Setelah build di atas, gunakan `--repeat-scans` untuk meneruskan pengujian yang sama sekitar
dua menit. Aplikasi memutar satu WAV hening sepanjang tiga menit dan menutup sendiri setelah
pengujian. Mode singkat tetap tersedia tanpa argumen.

```powershell
$dir = (Resolve-Path 'MusicPlayer/bin/x64/ScanPlayback/net10.0-windows10.0.19041.0/win-x64').Path
$run = Start-Process -FilePath "$dir/MusicPlayer.exe" -WorkingDirectory $dir -WindowStyle Hidden -PassThru -Wait -ArgumentList '--repeat-scans'
$log = Get-Content "$dir/scan-playback.log" -ErrorAction Stop
$log | Select-Object -Last 5
if ($run.ExitCode -ne 0 -or $log[0] -notlike "Process $($run.Id),*" -or
    $log[-1] -ne 'PASS' -or ($log -like 'Automatic scan:*').Count -ne 30) {
    throw 'Periksa hasil pengujian scan otomatis'
}
```

Scan manual pertama mengaktifkan pengawasan folder. Dalam setiap siklus, alat menambah
128 WAV, menulis ulang file yang sama dengan panjang dua kali lipat, lalu menghapusnya.
Setelah setiap perubahan, alat menunggu LibraryWatcher menjalankan scan dan memeriksa hasil
di Settings serta jumlah, path dan ukuran file di database. Sepuluh siklus menghasilkan
30 pengamatan scan otomatis. Semua file berada di folder sementara profil.

- `Automatic scan` mencakup permintaan PCM selama scan otomatis berlangsung.
- `Including wait` mencakup seluruh rentang sejak akhir pengamatan sebelumnya, termasuk
  penulisan file, jeda timer dan scan. Jumlahkan baris ini saja untuk mengukur kesinambungan
  pemutaran selama rangkaian perubahan. Menambahkan angka dari kedua jenis baris akan
  menghitung sebagian permintaan dua kali.
- Pencatat menyimpan 8.192 bacaan terbaru. Setiap rentang diringkas sebelum slot lama
  terpakai lagi. Pengukuran yang sudah tertimpa menghasilkan kesalahan eksplisit.

## Retensi artwork

```powershell
dotnet run --project MusicPlayer.LibraryLab -c Release -- --profile-artwork
```

Mode ini berjalan di proses terpisah sebelum LibraryLab membuka database. Ia menggunakan implementasi
`ArtworkCache` dari branch saat ini dengan 411 path sintetis, pemuatan sinkron, dan objek penanda
sebagai pengganti bitmap. Ia tidak membaca koleksi musik. Kode keluar 1 menandakan hasil di luar ekspektasi.

| Fase | Operasi | Penanda gambar hidup | Objek tampilan hidup |
|---|---|---:|---:|
| initial | Tampilkan 411 album | 411 | 411 |
| replaced | Ganti semua cover 30 kali sambil mempertahankan tampilan | 411 | 411 |
| closed | Lepas semua tampilan | 129 | 0 |
| invalidated | Buang semua entri setelah tampilan dilepas | 0 | 0 |
| scroll | Baca 411 cover, pertahankan semua data album | 129 | 0 |
| nearby | Baca ulang 65 album terakhir sebanyak 30 kali | 129 | 0 |
| back | Kembali ke 65 album pertama | 129 | 0 |

Cache membuang hasil yang paling lama tidak dipakai ketika mencapai 256 entri atau anggaran
perkiraan 64 MiB. Setiap ukuran dihitung terpisah. Untuk sampul persegi selebar 360 piksel,
perkiraannya 360 × 360 × 4 byte per gambar sehingga 129 gambar muat. Hasil kosong hanya
menghabiskan satu slot. Gambar yang masih tampil dapat tetap hidup di luar cache.

Jumlah objek dihitung lewat referensi lemah setelah GC terkontrol. Penghitung pemuatan direset
sebelum fase `scroll`. Harapkan 411 pembacaan setelah `scroll` dan `nearby`, lalu 476 setelah
`back`. Ukur memori proses dan GPU secara terpisah karena ukuran gambar asli, alokasi WinUI,
dan pemuatan yang masih berjalan tidak tercakup dalam estimasi.

Untuk menguji WinUI, buka Albums pada ukuran jendela tetap, telusuri sampai akhir koleksi,
mundur sedikit, lalu kembali ke awal. Ulangi tiga kali dalam satu proses. Bandingkan jumlah
`BitmapImage` setelah GC di posisi yang sama. Pastikan cover yang terpakai kembali masih
sesuai dengan album, termasuk saat kembali dari halaman detail dan setelah mengganti artwork.

## Heap proses WinUI

Catat versi biner yang benar-benar sedang berjalan. Build ulang di repo tidak mengganti proses yang sudah
dibuka. Ambil sampel alami lebih dulu. Jalankan dari root repo di PowerShell 7 dengan dotnet-counters dan
dotnet-gcdump yang sudah dipasang lokal menggunakan `dotnet tool install <nama> --tool-path MusicPlayer/obj/diagnostics`.

```powershell
$app = Get-Process MusicPlayer
$prefix = "MusicPlayer/obj/profiles/$(Get-Date -Format yyyyMMdd-HHmmss)-$($app.Id)"
$null = New-Item -ItemType Directory -Force MusicPlayer/obj/profiles
./MusicPlayer/obj/diagnostics/dotnet-counters.exe collect -p $app.Id --counters System.Runtime --format csv --duration 00:00:01:00 -o "$prefix-runtime.csv"
```

Saat pemutar sudah dijeda, ambil grafik heap jika dibutuhkan. Langkah ini memicu GC penuh dan bisa
menghentikan eksekusi sesaat. Hindari saat musik berjalan. Simpan hasil hanya di folder profil lokal.

```powershell
./MusicPlayer/obj/diagnostics/dotnet-gcdump.exe collect -p $app.Id -o "$prefix.gcdump"
./MusicPlayer/obj/diagnostics/dotnet-gcdump.exe report "$prefix.gcdump" | Set-Content "$prefix-heap.txt"
```

Bandingkan jumlah instance setelah beberapa siklus identik dan periksa jalur referensi ke akar GC.
Angka `last_collection` mencerminkan GC terakhir. Byte wrapper .NET tidak mencakup seluruh alokasi native
WinUI. Jika alat memperingatkan buffer dapat kehilangan event, laporkan keterbatasan itu.

## Uji regresi jendela pemutar

Pakai Release x64 dengan pemutaran dijeda. Setelah jendela utama siap, ambil sampel awal.
Jalankan skenario berikut dalam proses yang sama. Kembali ke jendela utama dengan tombol ×
di akhir setiap putaran. Ambil sampel setelah putaran ketiga dan keenam tiap skenario.

| Urutan | Skenario per putaran | Jendela yang dibuat dalam enam putaran |
|---|---|---:|
| 1 | Buka MiniPlayer lalu tutup | 6 |
| 2 | Buka fullscreen dari menu utama lalu tutup | 6 |
| 3 | MiniPlayer → fullscreen → Esc ke MiniPlayer lalu tutup | 18 |

Tunggu animasi selesai, perbarui `$prefix` untuk setiap sampel, lalu ambil grafik heap seperti di atas.
Periksa juga jumlah handle dan memori privat secara terpisah.

```powershell
Select-String -Path "$prefix-heap.txt" -Pattern 'MusicPlayer\.(MiniPlayerWindow|NowPlayingWindow|Controls\.LyricsView)\s'
Get-Process -Id $app.Id | Select-Object Id, HandleCount, PrivateMemorySize64
```

Setelah GC, jumlah kedua jenis jendela harus kembali ke nol. Jumlah `LyricsView` harus kembali
ke nilai awal karena jendela utama juga memiliki satu panel lirik. Jika tetap bertambah, periksa
langganan `Window.Closed`, `Window.Activated` dari x:Bind pada Window, dan `DispatcherQueueTimer.Tick`.
Periksa pertumbuhan handle walaupun objek .NET sudah dilepas.

Ulangi sambil mengganti panel lirik dan antrean, termasuk menutup pemutar sebelum animasi selesai.
Pastikan hanya satu pemutar terlihat, jendela utama kembali setelah ×, serta judul panjang, artis,
sampul, waktu dan daftar antrean mengikuti perubahan lagu. Jangan memicu GC paksa saat audio berjalan.
