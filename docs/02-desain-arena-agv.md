*Kelompok 1 · Dokumentasi pembuatan · Desain v0.2*

# Desain Arena dan AGV

> Revisi 13 November 2026, dari snapshot 7 Oktober. Peta arena tidak berubah. Konsep AGV disesuaikan dengan N20, bumper samping, dan tanpa servo radar/VL6180X. Gambar `assets/konsep-agv-tiga-tampak.svg` masih versi lama (radar servo, VL6180X, strip lampu); ikuti tabel di bawah bila berbeda.

Peta arena yang dipakai, alternatif peta beserta ukurannya, konsep tata letak AGV dalam tiga tampak, dan referensi desain untuk tim mekanik. Semua angka diturunkan dari requirement (CON-03, CON-05, CON-08, PR-13, PR-17, PR-27, PR-28, ENV-04, ENV-08, ENV-09, ENV-15); kalau desain mengubah salah satu angka itu, requirement-nya ikut direvisi lebih dulu.

## 1 · Peta terpilih: grid 3 × 3, sembilan node

![Peta grid 3 × 3 sembilan node](assets/arena-grid-9-node.svg)

| Parameter | Nilai |
|---|---|
| Permukaan (spanduk doff, final) | 280 × 280 cm |
| Area jalur | 200 × 200 cm |
| Jarak antar-node (panjang edge) | 100 cm, semua edge sama |
| Jumlah node dan edge | 9 node (A–I), 12 edge |
| Lakban | Lakban listrik hitam 19 mm, total 12 m |
| Tag RFID | 9, satu per node |
| Margin jalur ke tepi permukaan | 40 cm di keempat sisi (ENV-08, ENV-09) |
| Lantai bebas yang dibutuhkan | ±3,2 × 3,2 m (permukaan + rak di luar tepi) |
| Asal koordinat | Sudut kiri bawah permukaan; node A di (40, 40) cm |
| Permukaan pengembangan | Karton duplex + lakban; uji fase 1 di ubin 30 × 30 cm |

| Node | Koordinat (cm) | Jenis | Peran MES |
|---|---|---|---|
| A | (40, 40) | Sudut | Gudang bahan baku, home AGV |
| B | (140, 40) | Pertigaan | Persimpangan |
| C | (240, 40) | Sudut | Stasiun proses 1 |
| D | (40, 140) | Pertigaan | Persimpangan |
| E | (140, 140) | Perempatan | Persimpangan |
| F | (240, 140) | Pertigaan | Persimpangan |
| G | (40, 240) | Sudut | Stasiun proses 2 |
| H | (140, 240) | Pertigaan | Persimpangan |
| I | (240, 240) | Sudut | Gudang barang jadi |

Aturan routing: rute terpendek, lalu belokan paling sedikit, lalu ID node terkecil. Aturan tie-break ini wajib karena dari A ke I ada enam rute yang sama-sama 400 cm; tanpa aturan itu rute yang dipilih bisa berubah di setiap percobaan dan tes S1 tidak bisa diulang.

Risiko yang sudah diketahui ada tiga. Node E adalah satu-satunya perempatan, paling sulit untuk deteksi persimpangan dan penerimaan garis setelah berputar (FR-60), jadi tes N4 dilakukan khusus di E. Biaya lakban, tag, dan spanduk hampir dua kali lipat dibanding peta 6 node. Ruang demo harus muat ±3,2 × 3,2 m termasuk rak.

## 2 · Alternatif peta dan ukurannya

![Perbandingan empat alternatif peta pada skala yang sama](assets/arena-perbandingan-alternatif.svg)

| Alternatif | Permukaan | Area jalur | Edge | Node | Lakban | Tag RFID | Kapan dipakai | Konsekuensi |
|---|---|---|---|---|---|---|---|---|
| A · Grid 3 × 3, margin 40 cm (dipilih) | 280 × 280 cm | 200 × 200 cm | 100 cm | 9 | 12 m | 9 | Ruang demo ≥ 3,2 × 3,2 m | Memenuhi ENV-08 dan ENV-09 dari arah mana pun AGV datang |
| B · Grid 3 × 3, margin 30 cm | 260 × 260 cm | 200 × 200 cm | 100 cm | 9 | 12 m | 9 | Tepi arena tanpa dinding, rak hanya di samping jalur | Margin depan node ujung 30 cm, di bawah ENV-09 (40 cm); AGV tidak boleh tiba di stasiun menghadap rak |
| C · Grid 3 × 3 kompak | 200 × 200 cm | 140 × 140 cm | 70 cm | 9 | 8,4 m | 9 | Ruang hanya 2 × 2 m | Edge 70 cm terlalu pendek untuk demo halangan: zona deteksi 35 cm + jarak henti 10 cm + panjang badan memakan hampir seluruh edge; margin 30 cm juga di bawah ENV-09 |
| D · Tangga 2 × 3, enam node | 200 × 200 cm | 120 × 120 cm | 60 cm (horizontal), 120 cm (vertikal) | 6 | 6 m | 6 | Anggaran atau ruang sangat terbatas | Tanpa perempatan (lebih mudah untuk sensor garis); rerouting lebih sedikit pilihan; edge horizontal 60 cm tidak bisa dipakai untuk demo halangan |

### Alternatif D secara rinci

![Peta tangga 2 × 3 enam node](assets/arena-alternatif-tangga-6-node.svg)

Usulan awal sebelum grid dipilih. Node berjarak 40 cm dari tepi arena 200 × 200 cm, sehingga area jalur 120 × 120 cm dengan tiga jalur vertikal berjarak 60 cm. Dari A ke F ada tiga rute sama panjang (240 cm): A-B-C-F, A-D-E-F, dan A-B-E-F. Memblokir satu edge selalu menyisakan rute lain, dan skenario "tidak ada rute" (FR-21) cukup dengan memblokir A-B dan A-D. Stasiun di A, C, D, F; persimpangan T di B dan E.

## 3 · Konsep tata letak AGV

![Konsep tata letak AGV, tiga tampak](assets/konsep-agv-tiga-tampak.svg)

| Batas | Nilai | Sumber |
|---|---|---|
| Jejak badan | ≤ 300 × 300 mm | CON-03 |
| Tinggi | ≤ 200 mm di atas ground clearance (±220 mm total), termasuk HP, tray, lampu | CON-03, OPEN-01 |
| Massa total | ≤ 2,5 kg termasuk payload (usulan OPEN-18) | PR-13 |
| Roda | Differential drive, motor N20 6 V 71 rpm, roda Ø60 mm, poros di tengah badan | CON-08 |
| Tumpuan | 4 ball caster di sudut dengan pegas | CON-08 |
| Traksi | ≥ 35% berat di roda penggerak | PR-28 |
| Radius sapuan putar | R = 21,2 cm (setengah diagonal badan 30 × 30 cm); jarak bebas saat putar 30 cm; dijaga bumper samping, tanpa pemantauan sebelum kontak | PR-27, OPEN-07 |
| Sensor halangan depan | 8–10 cm dari lantai, zona dari dekat lantai sampai tinggi AGV | PR-17 |
| Array IR | ±13 cm di depan poros (dipakai di perhitungan jarak antar-jalur) | ENV-15 |

Prinsip yang harus dijaga tim desain, walaupun bentuknya diubah:

- **Lantai bawah adalah lantai berat.** Motor, baterai, driver, dan buck ada di base plate (kayu atau triplek, lihat Komponen I-01). Baterai tepat di atas poros, supaya PR-28 terpenuhi dan pusat massa serendah mungkin.
- **Lantai tengah untuk elektronik.** F401, Blue Pill F103, ESP32-S3, dan kipas, jauh dari arus motor tetapi dekat ke semua sensor.
- **Dek atas untuk interaksi manusia.** Tray di depan (mudah dijangkau saat loading dari samping), HP rebah atau miring di belakang sebagai panel status, E-stop di sudut belakang, dan 8 LED status di tepi supaya terlihat dari beberapa arah.
- **Sensor mengikuti requirement, bukan estetika.** Sensor depan 8–10 cm dari lantai, array IR sekitar 13 cm di depan poros, bumper depan, kiri, dan kanan tidak tertutup casing.
- **Kardus hanya kulit.** Semua beban ditahan base plate dan dek yang disambung spacer. Casing diberi potongan untuk sensor, ventilasi, saklar, dan port charge. Bagian kritis (bracket, dudukan sensor) dicetak 3D.

Dua hal yang dicek saat menggambar detail: RFID reader jangan terlalu dekat dengan sel baterai, karena casing logam sel melemahkan jangkauan baca 13,56 MHz; dan dek atas sangat padat (tray, HP, E-stop, lampu, magnetometer), jadi ukur ulang dengan dimensi payload uji sebelum memotong material.

## 4 · Referensi desain AGV

Gabungan yang diusulkan: jejak dan posisi roda dari Kiva, susunan dalam dari TurtleBot, dan kulit luar dari MiR. Foto produk tidak disalin ke dokumen ini karena hak ciptanya milik pembuatnya; buka tautan untuk melihat tampaknya.

| Referensi | Jenis | Yang diambil | Yang tidak ditiru | Tautan |
|---|---|---|---|---|
| MiR100 / MiR250 (Mobile Industrial Robots) | AMR industri | Bentuk kotak rendah, dek atas datar untuk tray atau modul, strip lampu status keliling | Ukuran, laser scanner, penggerak industri | [MiR250 di automate.org](https://www.automate.org/products/mir-mobile-industrial-robots/mir250) |
| Amazon Kiva drive unit | AGV gudang | Roda penggerak di tengah, badan simetris, putar di tempat (zero-radius) | Mekanisme angkat rak | [Kiva di ROBOTS Guide](https://robotsguide.com/robots/kiva), [keluarga Amazon Robotics](https://www.allaboutlean.com/amazon-robotics-family) |
| TurtleBot3 Waffle Pi (ROBOTIS) | Robot riset/pendidikan | Pelat bertingkat dengan spacer pada ukuran yang hampir sama (281 × 306 mm); elektronik bisa diakses tanpa membongkar semua | Rangka terbuka, sensor di atas | [Fitur di e-Manual ROBOTIS](https://emanual.robotis.com/docs/en/platform/turtlebot3/features/), [panduan perakitan](https://github.com/ROBOTIS-GIT/emanual/blob/master/docs/en/platform/turtlebot3/quick_start/hardware_setup.md), [kit upgrade 3D-print](https://github.com/travisguy-exe/LEONARDO-turtlebot3-wafflepi-upgrade-kit) |
| Linorobot | Robot DIY 2WD | Komponen umum (motor gearbox dengan encoder, MCU, SBC) dan wiring motor–driver–encoder | ROS dan SBC | [linorobot.org](https://linorobot.org/), [GitHub](https://github.com/linorobot/linorobot), [Base Controller](https://linorobot.org/base-controller/) |
| Festo Robotino | Robot mobile pendidikan | Sensor disembunyikan di balik jendela casing, bumper keliling di dasar | Roda omni tiga arah | [Robotino di Wikipedia](https://en.wikipedia.org/wiki/Robotino), [Festo Didactic InfoPortal](https://ip.festo-didactic.com/InfoPortal/Robotino/Overview/EN/index.html) |
| Omron LD-90 | AMR industri | Badan rendah dengan modul atas, jendela sensor dan lampu status | Ukuran dan laser scanner | [Omron LD Series](https://robotics.omron.com/products/mobile-robots/ld-series/) |
| Kit line follower pendidikan | Kit hobi | Posisi array sensor garis: bawah depan, sangat dekat lantai, di ujung depan badan | Rangka akrilik tipis yang melentur di bawah beban | — |

Penempatan komponen dari gabungan referensi tersebut:

| Posisi | Isi |
|---|---|
| Depan bawah | Array IR menghadap lantai, jendela ToF dan HC-SR04 di ketinggian 8–10 cm, bumper melintang |
| Bawah tengah | Pembaca RFID di dekat poros roda, berjarak dari sel baterai |
| Sisi kiri dan kanan | Bumper micro switch (OPEN-07), lubang ventilasi |
| Atas | Tray dengan bibir dan alas karet di atas load cell, E-stop di sudut belakang, LED status di tepi atas, HP sebagai panel status |
| Belakang | Saklar utama, port charge XT30 (IF-31), panel DIP isolasi rail. Bumper belakang: OPEN-20 |
| Sudut atas | Magnetometer, jauh dari motor dan kipas |
