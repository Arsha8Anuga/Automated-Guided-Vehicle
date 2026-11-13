*Kelompok 1 · Dokumen kebutuhan · Requirement v0.2*

# Requirement AGV Kelompok 1

> Revisi 13 November 2026, dari snapshot 7 Oktober. Versi interaktif lama: <https://claude.ai/artifact/KWwoaruAzZDT1BLu6Djuth> (belum diperbarui).
>
> Perubahan revisi ini:
> - Butir yang di snapshot berstatus "Belum direview" ditandai **Disetujui**, karena sudah disetujui tim di luar dokumen (dicatat 23 Oktober).
> - Butir yang isinya berubah karena keputusan hardware 23 Oktober–13 November ditandai **Perlu disetujui ulang** dan diberi "Catatan revisi 13 Nov".
> - Keputusan baru masuk ke OPEN-17 sampai OPEN-21. OPEN-17 (rail motor) sudah disetujui; sisanya berstatus **Perlu diskusi**.
> - Daftar lengkap perubahan ada di README.

Prioritas: **Wajib** harus ada saat demo; **Sebaiknya** dikerjakan bila gate G2 lolos tepat waktu; **Bonus** hanya bila G3 lolos. Butir "Perlu disetujui ulang" isinya berubah setelah disetujui.

## Ringkasan status

| Bagian | Butir | Disetujui | Perlu disetujui ulang | Perlu diskusi | Ditolak | Belum direview |
|---|---|---|---|---|---|---|
| 0 · Keputusan terbuka | 21 | 17 | 0 | 4 | 0 | 0 |
| 1 · Tujuan dan scope | 4 | 4 | 0 | 0 | 0 | 0 |
| 2 · Batasan | 8 | 6 | 2 | 0 | 0 | 0 |
| 3 · Kebutuhan fungsional | 66 | 62 | 4 | 0 | 0 | 0 |
| 4 · Kebutuhan performa | 29 | 23 | 6 | 0 | 0 | 0 |
| 5 · Kebutuhan safety | 35 | 27 | 8 | 0 | 0 | 0 |
| 6 · Lingkungan | 16 | 16 | 0 | 0 | 0 | 0 |
| 7 · Interface | 20 | 17 | 3 | 0 | 0 | 0 |
| 8 · Verifikasi | 50 | 42 | 8 | 0 | 0 | 0 |
| **Total** | **249** | **214** | **31** | **4** | **0** | **0** |

| Prioritas | Jumlah butir |
|---|---|
| Wajib | 161 |
| Sebaiknya | 58 |
| Bonus | 5 |

## Bagian 0 · Keputusan terbuka

Butir yang belum diputuskan. Isi nilai yang disepakati pada kolom isian, lalu tandai statusnya. Usulan awal tertulis pada catatan.

### OPEN-01 · Tinggi maksimal AGV

**Status:** Disetujui

Menentukan ruang untuk HP, tray, dan payload, risiko terguling, serta tinggi zona deteksi halangan (PR-17).

**Catatan:** Disepakati: tinggi ≤ 20 cm di atas ground clearance, termasuk HP, tray, dan lampu status.

**Isian tim saat review:** disini tingginya jangan lebih dari 20cm (belum termasuk roda)

### OPEN-02 · Threshold baterai

**Status:** Disetujui

Tingkat peringatan, rendah, dan kritis (SR-19, FR-37).

**Catatan:** Usulan: peringatan 30%, rendah 20%, kritis 10% sisa energi atau tegangan di bawah beban < 12,0 V (3,0 V/sel), mana yang lebih dulu. Harus jauh di atas UVP BMS (~10 V).

**Isian tim saat review:** ya ikuti saranmu

### OPEN-03 · Threshold suhu driver motor

**Status:** Disetujui

Peringatan dan kritis (SR-21).

**Catatan:** Usulan: 60 °C / 75 °C, disesuaikan dengan datasheet driver.

**Isian tim saat review:** ya ikuti saranmu

### OPEN-04 · Threshold suhu baterai

**Status:** Disetujui

Peringatan dan kritis (SR-21).

**Catatan:** Usulan: 45 °C / 55 °C. LiFePO4 umumnya dibatasi ~60 °C saat discharge.

**Isian tim saat review:** ya ikuti saranmu

### OPEN-05 · Batas arus motor

**Status:** Disetujui

Threshold arus berlebih dan durasinya (SR-20).

**Catatan:** Diisi setelah varian motor dipilih dan M1 diukur. Usulan bentuk: > 0,8 × arus stall selama > 200 ms.

**Isian tim saat review:** ya ikuti saranmu

**Catatan revisi 13 Nov:** Motor berganti ke N20 6 V 71 rpm (OPEN-17), jadi M1 diulang dengan motor baru. Shunt R005 di INA3221 punya offset ±16 mA; ambang arus berlebih harus jauh di atas itu (misalnya > 300 mA selama > 200 ms saat PWM aktif dan encoder diam), dan offset dikalibrasi nol saat boot.

### OPEN-06 · Alternatif pin allocation STM32

**Status:** Disetujui

Pilih A–E (lihat IF-05).

**Catatan:** Disepakati: A. Array IR analog (modul dengan pin AO per kanal) lewat mux analog CD74HC4067; GPIO expander hanya untuk sinyal lambat non-safety (lampu, buzzer, kipas), di bus I²C kedua.

**Isian tim saat review:** disini karena IR sudah pakai modul jadi yang mengirim digital jadi kayaknya jangan pakai mux analog, paling bisa shift register atau mux digital. GPIO expander juga dibutuhkan (dengan catatan bahwa sinyalnya adalah sinyal rendah bukan untuk yang cepat)

**Catatan revisi 13 Nov:** Diputuskan 23–28 Oktober, menggantikan alternatif A. Board STM32F401RET6 (16 kanal ADC): array IR 8 kanal masuk langsung ke ADC tanpa mux. Co-processor Blue Pill STM32F103C6T6 menangani housekeeping (sense VBAT/VMOT, NTC, kipas, LED status lewat ULN2803, HX711, HC-SR04P). GPIO expander (MCP23017) tidak dipakai. CD74HC4067 dipakai di F103 sebagai pemeriksa tegangan rail. Lihat IF-05 dan dokumen Elektronik.

### OPEN-07 · Pemantau area putar

**Status:** Disetujui

Radar servo samping (desain utama) atau bumper samping & belakang (alternatif).

**Catatan:** Keduanya memenuhi FR-50 dan PR-27. Diputuskan saat BOM.

**Isian tim saat review:** ini kita sesuaikan dengan desain dan harga

**Catatan revisi 13 Nov:** Dipilih **bumper micro switch kiri dan kanan** (13 November). Servo radar, PCA9685, dan VL53L0X radar samping tidak dipakai. Bumper belakang belum diputuskan (OPEN-20). Bumper hanya bereaksi setelah kontak, jadi FR-50, PR-27, SR-27, dan N7 ditulis ulang.

### OPEN-08 · Jenis dan lebar lakban jalur

**Status:** Disetujui

Menentukan pitch dan lebar array IR (PR-26, ENV-06).

**Catatan:** Usulan: lakban listrik hitam ~19 mm.

**Isian tim saat review:** ya sesuai usulanmu

### OPEN-09 · Material arena

**Status:** Disetujui

Permukaan arena pengembangan dan final.

**Catatan:** Usulan: karton duplex + lakban selama pengembangan; spanduk doff + lakban setelah layout final.

**Isian tim saat review:** ya sesuai usulanmu

### OPEN-10 · Deployment server dan broker MQTT

**Status:** Disetujui

Lokal, server rumah lewat internet, atau gabungan.

**Catatan:** Bebas, asalkan memenuhi IF-16 dan lulus C1 di jaringan demo.

**Isian tim saat review:** tergantung bagaimana nanti saat test

### OPEN-11 · Toleransi heading

**Status:** Disetujui

Untuk validitas deteksi halangan (FR-45) dan penerimaan garis baru (FR-60).

**Catatan:** Usulan: ±10–15°.

**Isian tim saat review:** ya sesuai usulan

### OPEN-12 · Batas waktu link HP ↔ SCADA

**Status:** Disetujui

Sebelum SAFE_STOP (SR-29).

**Catatan:** Usulan: default 3 s, dapat dikonfigurasi di mode Maintenance.

**Isian tim saat review:** ya sesuai yang kau usulkan

### OPEN-13 · Media link HP ↔ ESP32

**Status:** Disetujui

USB CDC atau Wi-Fi UDP.

**Catatan:** Aturan: coba USB dulu; bila belum jalan dalam 2 hari kerja, beralih ke Wi-Fi UDP. Media yang lolos menjadi final untuk C1–C5.

**Isian tim saat review:** untuk sekarang pakai cdc dulu

### OPEN-14 · Bentuk C5

**Status:** Disetujui

Cara HP menyala sendiri setelah daya logika kembali.

**Catatan:** Usulan: optocoupler (PC817) paralel dengan kontak tombol power HP, dikendalikan ESP32 (tekan 2–3 s); kabel ke pad lewat flex extender atau kabel tipis yang direkatkan. Alternatif: MOSFET sinyal kecil setelah pad dan ground diverifikasi.

**Isian tim saat review:** jadi nanti ada dip switch untuk lokalisasi mematikan sumber,  dan satu tombol switch besar untuk mematikan seluruh sistem

### OPEN-15 · Permukaan uji fase 1

**Status:** Disetujui

Lantai yang paling mirip dengan rencana arena.

**Catatan:** Belum diputuskan.

**Isian tim saat review:** ubin biasa 30 x 30 cm

### OPEN-16 · Pemilik firmware STM32 dan software HP/MES/SCADA

**Status:** Disetujui

Harus terisi paling lambat saat komponen pertama datang.

**Catatan:** TBD.

**Isian tim saat review:** semuanya satu orang tapi orang itu sebagai arsitek dan integrasi

### OPEN-17 · Rail motor untuk N20 6 V

**Status:** Disetujui

Motor penggerak sekarang N20 (JGA12-N20) 6 V dengan encoder, 71 rpm, roda Ø60 mm (keputusan 13 November). VMOT di desain lama adalah VBAT setelah relay E-stop: 12,8 V nominal, 14,4 V saat diisi, lebih dari 2× tegangan rating motor.

**Catatan:** Diputuskan 13 November: **dua XL4015**. XL4015 #1 menjadi rail motor `VMOT_6V` 6,0–6,5 V setelah relay (batas CC ±2,5–3 A); XL4015 #2 tetap untuk `+5V_AKT` (kipas, buzzer, LED). Jangan di bawah 6 V, karena BTS7960 butuh minimal ±5,5 V. SMBJ15A tetap di sisi 12,8 V; rail 6 V diberi TVS sendiri (mis. SMBJ7.0A) dekat BTS7960. Parameter `pwm_duty_max` tidak dipakai.

**Isian tim saat review:** sudah beli XL4015 lagi, jadi ada 2

### OPEN-18 · Massa total dan payload maksimum

**Status:** Perlu diskusi

PR-12 (payload 2 kg) dan PR-13 (massa ≤ 7 kg) dihitung untuk motor JGB37-520. N20 jauh lebih kecil.

**Catatan:** Usulan sementara: payload ≤ 1 kg, massa total ≤ 2,5 kg termasuk payload (asumsi AGV ±1 kg + payload 1 kg, ditambah margin). Angka final setelah AGV ditimbang dan torsi N20 dari penjual dicek. Ikut berubah: `payload_max_g` dan alarm OVERWEIGHT di kontrak, SOP loading.

**Isian tim saat review:**

### OPEN-19 · Kecepatan

**Status:** Perlu diskusi

Kecepatan tanpa beban N20 71 rpm dengan roda Ø60 mm ≈ 0,223 m/s. Aturan headroom ±1,5× di PR-13 memberi kecepatan roda maksimum ±47 rpm, atau ±0,15 m/s.

**Catatan:** Usulan: `v_max` 0,15 m/s, `v_edge` 0,12 m/s, `v_approach` 0,06 m/s, `v_manual_max` 0,10 m/s (PR-01, PR-02, SR-35). Setelah AGV jalan, ukur kecepatan nyata di arena dan setel ulang.

**Isian tim saat review:**

### OPEN-20 · Bumper belakang dan identifikasi sisi

**Status:** Perlu diskusi

OPEN-07 yang disetujui menyebut bumper samping **dan belakang**. Keputusan 13 November hanya menyebut kiri dan kanan. AGV boleh mundur sampai 5 cm (FR-51).

**Catatan:** Pilihan: (a) tambah bumper belakang; (b) tanpa bumper belakang, mundur hanya di node setelah zona belakang diperiksa operator; (c) mundur dihapus. Identifikasi sisi: rantai NC seri depan → kiri → kanan, titik antar-saklar disadap ke pin cadangan F401 (PA4, PA7) lewat 1 kΩ, sehingga firmware tahu sisi DEPAN, KIRI, atau KANAN. Butuh minimal 4 micro switch (2 depan, 1 kiri, 1 kanan).

**Isian tim saat review:**

### OPEN-21 · Arus per motor

**Status:** Perlu diskusi

VMOT diukur satu shunt untuk dua motor, dan pin IS BTS7960 tidak akurat di bawah ±1 A, jadi stall per motor tidak bisa dibedakan.

**Catatan:** Usulan: INA3221 #1 kanal 2 ke VS BTS7960 kiri, INA3221 #2 kanal 2 ke VS BTS7960 kanan. Rail aktuator +5V_AKT tidak lagi diukur. Jumlah shunt tetap 9 (semua R005).

**Isian tim saat review:**

## Bagian 1 · Tujuan dan scope

Apa yang dibangun dan batasnya.

### SCOPE-01 · Tujuan

**Status:** Disetujui

Membangun prototype AGV yang menjalankan mission pemindahan barang dari MES, dipantau dan dikendalikan secara supervisory lewat SCADA, dalam arena prototype.

### SCOPE-02 · Di dalam scope

**Status:** Disetujui

Satu AGV, satu arena, mission point-to-point (asal → tujuan), loading dan unloading manual oleh mahasiswa, rerouting saat edge terblokir, mode Auto, Semi-Auto, Manual, dan Maintenance, serta penanganan fault dasar.

### SCOPE-03 · Di luar scope

**Status:** Disetujui

Banyak AGV dan traffic management, mekanisme lift atau loading otomatis, obstacle avoidance (hanya deteksi lalu berhenti), charging otomatis, dan optimasi penjadwalan.

### SCOPE-04 · Fase pengerjaan

**Status:** Disetujui

Fase 1: validasi mobile base dan rantai komunikasi. Fase 2: navigasi, sensor, payload. Fase 3: integrasi MES/SCADA dan uji sistem.

## Bagian 2 · Batasan

Hal yang tidak bisa diubah oleh desain.

### CON-01

**Prioritas:** Wajib · **Status:** Disetujui

Anggaran perangkat keras maksimal Rp 300.000 per anggota.

### CON-02

**Prioritas:** Wajib · **Status:** Disetujui

Rencana alat selesai 11 Oktober 2026; sistem terintegrasi dengan MES dan didemokan paling lambat akhir November 2026.

### CON-03

**Prioritas:** Wajib · **Status:** Perlu disetujui ulang

Dimensi AGV maksimal 300 × 300 mm; tinggi maksimal 20 cm di atas ground clearance, termasuk HP, tray dengan bibir, dan lampu status (OPEN-01). Konsekuensi: HP dipasang rebah atau miring, tidak berdiri.

### CON-08

**Prioritas:** Wajib · **Status:** Disetujui

Konfigurasi roda: dua roda penggerak differential drive dengan poros di tengah chassis, dan empat ball caster di sudut. Caster dipasang dengan pegas atau sedikit lebih tinggi dari bidang roda penggerak sehingga roda penggerak selalu menanggung beban minimum (PR-28).

### CON-04

**Prioritas:** Wajib · **Status:** Disetujui

High-level controller memakai HP Samsung A33 yang tersedia (LineageOS, root, SSH, Termux), dengan baterai di-bypass dan disuplai dari rail AGV.

### CON-05

**Prioritas:** Wajib · **Status:** Perlu disetujui ulang

Arena dibuat sendiri: area jalur 2 × 2 m, permukaan 280 × 280 cm (ENV-04).

### CON-06

**Prioritas:** Wajib · **Status:** Disetujui

Casing AGV dari kardus dan hanya berfungsi sebagai pelindung; seluruh beban struktural ditahan base plate yang kaku. Bagian kritis menggunakan 3D print.

### CON-07

**Prioritas:** Wajib · **Status:** Disetujui

Arsitektur controller: HP sebagai high-level controller, ESP32-S3 sebagai communication controller dan supervisor, STM32 sebagai real-time controller.

## Bagian 3 · Kebutuhan fungsional

Apa yang harus bisa dilakukan sistem.

### FR-01 · Mission

**Prioritas:** Wajib · **Status:** Disetujui

AGV menerima mission (ID, node asal, node tujuan) dari MES.

### FR-02 · Mission

**Prioritas:** Wajib · **Status:** Disetujui

AGV bergerak ke node asal, berhenti, dan menunggu loading.

### FR-03 · Mission

**Prioritas:** Wajib · **Status:** Disetujui

Selama loading dan unloading, penggerak AGV dinonaktifkan (state LOCKED).

### FR-04 · Mission

**Prioritas:** Wajib · **Status:** Perlu disetujui ulang

AGV mengukur berat payload dengan load cell saat diam. Mission tidak dilanjutkan bila payload tidak terdeteksi atau melebihi batas. Load cell di-tare ulang setiap kali tray kosong di stasiun.

**Usulan perubahan dari tim:** load cell tetap di pertahankan saat dalam perjalanan, tetapi drift harus di reduksi menggunakan algoritma

### FR-04a · Mission

**Prioritas:** Bonus · **Status:** Disetujui

Saat bergerak, load cell dipakai untuk memastikan payload masih ada: HX711 pada 10 SPS, sampel dibuang selama akselerasi/deselerasi atau saat IMU mendeteksi getaran besar, sisanya dilewatkan median filter ±1 s. Alarm bila berat turun di bawah 50% berat saat loading selama lebih dari 1 s. Pengukuran berat yang teliti hanya saat diam.

**Catatan:** Revisi dari usulan tim: load cell tetap aktif saat perjalanan dengan reduksi gangguan.

### FR-05 · Mission

**Prioritas:** Wajib · **Status:** Disetujui

Loading dinyatakan selesai setelah payload terdeteksi stabil dan dikonfirmasi operator.

### FR-06 · Mission

**Prioritas:** Wajib · **Status:** Disetujui

AGV bergerak ke node tujuan, berhenti, menunggu unloading, lalu memastikan payload sudah diambil.

### FR-07 · Mission

**Prioritas:** Wajib · **Status:** Disetujui

AGV melaporkan status setiap tahap mission ke MES, termasuk selesai dan gagal.

### FR-08 · Navigasi

**Prioritas:** Wajib · **Status:** Disetujui

AGV bernavigasi berdasarkan peta graf node dan edge.

### FR-09 · Navigasi

**Prioritas:** Wajib · **Status:** Disetujui

AGV mengenali node yang sedang dilewati atau dicapai.

### FR-10 · Navigasi

**Prioritas:** Wajib · **Status:** Disetujui

AGV menghitung rute ke tujuan, dan menghitung ulang rute ketika edge pada rutenya ditandai terblokir.

### FR-11 · Mode

**Prioritas:** Wajib · **Status:** Disetujui

AGV memiliki mode Auto, Semi-Auto, Manual, dan Maintenance.

### FR-12 · Mode

**Prioritas:** Wajib · **Status:** Disetujui

Di mode Manual, operator mengendalikan kecepatan dan arah AGV secara langsung dari laptop, tanpa garis dan tanpa node.

### FR-13 · Supervisory

**Prioritas:** Wajib · **Status:** Disetujui

Operator dapat memberi perintah Start, Pause, Resume, Stop, dan Reset Fault dari SCADA.

### FR-14 · Monitoring

**Prioritas:** Wajib · **Status:** Disetujui

AGV mengirim telemetri ke SCADA: posisi pada peta, state, mission aktif, kecepatan, status baterai, status payload, dan status koneksi.

$$
\mathbf{p} = \mathbf{p}_A + \frac{s}{\ell_{AB}}\,(\mathbf{p}_B - \mathbf{p}_A)
$$

*Posisi di peta SCADA: interpolasi pada edge A→B dari jarak tempuh encoder s dan panjang edge ℓ. Di-reset ke koordinat node saat node terkonfirmasi.*

### FR-15 · Monitoring

**Prioritas:** Wajib · **Status:** Disetujui

AGV mengirim alarm ke SCADA saat terjadi fault, beserta jenisnya.

### FR-16 · Payload

**Prioritas:** Sebaiknya · **Status:** Perlu disetujui ulang

Ditunda. Tidak ada sensor batas tray (VL6180X tidak dipakai, 13 November). Payload yang bergeser atau jatuh dideteksi tidak langsung lewat load cell saat bergerak (FR-04a).

**Catatan revisi 13 Nov:** Isi lama: AGV mendeteksi payload yang melewati batas tray dengan sensor tray, lalu berhenti dan masuk keadaan aman.

### FR-17 · Halangan

**Prioritas:** Wajib · **Status:** Disetujui

AGV mendeteksi halangan di jalurnya, berhenti, dan menunggu selama waktu tunggu yang dapat dikonfigurasi.

### FR-18 · Halangan

**Prioritas:** Sebaiknya · **Status:** Disetujui

Bila halangan hilang sebelum waktu tunggu habis, AGV melanjutkan rute semula.

### FR-19 · Halangan

**Prioritas:** Sebaiknya · **Status:** Disetujui

Bila halangan masih ada setelah waktu tunggu habis, edge ditandai terblokir; AGV melakukan putar balik 180° di tempat, kembali ke node sebelumnya, dan menghitung ulang rute dari sana.

### FR-20 · Halangan

**Prioritas:** Sebaiknya · **Status:** Disetujui

Edge dapat ditandai terblokir oleh operator dari SCADA (sebelum atau saat mission berjalan) maupun oleh deteksi halangan real-time.

### FR-21 · Halangan

**Prioritas:** Sebaiknya · **Status:** Disetujui

Bila tidak ada rute alternatif, AGV tetap berhenti, mengirim alarm, dan meminta keputusan operator lewat SCADA.

### FR-22 · Safety

**Prioritas:** Wajib · **Status:** Disetujui

AGV berhenti dan masuk keadaan aman saat E-stop ditekan, komunikasi hilang, baterai kritis, atau controller gagal (detail di Bagian 5).

### FR-23 · Gerak

**Prioritas:** Wajib · **Status:** Disetujui

AGV mampu melakukan zero-radius turn (putar di tempat, differential drive) minimal 180° di atas jalur, termasuk di tengah edge. Pivot turn boleh dipakai bila ruang sapuannya tersedia.

### FR-24 · Edge

**Prioritas:** Sebaiknya · **Status:** Disetujui

Edge yang diblokir oleh operator hanya dapat dibuka kembali oleh operator.

### FR-25 · Edge

**Prioritas:** Sebaiknya · **Status:** Disetujui

Edge yang diblokir oleh deteksi real-time dapat dibuka kembali oleh operator, atau dibuka otomatis setelah waktu buka-otomatis yang dapat dikonfigurasi.

### FR-25a · Edge

**Prioritas:** Sebaiknya · **Status:** Disetujui

Sistem membatasi frekuensi pemeriksaan ulang edge yang berulang kali terblokir berdasarkan riwayat pemblokiran. Setelah jumlah pemblokiran berulang mencapai batas yang dapat dikonfigurasi, edge tetap terblokir sampai dibuka operator.

$$
T_n = \min\!\left(T_0\,2^{\,n-1},\ T_{\max}\right)
$$

*Opsi 1, exponential backoff: waktu buka-otomatis ke-n.*

$$
c_e = \ell_e\,(1 + k\,s_e), \qquad s_e \leftarrow s_e\,e^{-\Delta t/\tau} + 1 \ \text{(setiap terblokir)}
$$

*Opsi 2, biaya edge berbasis riwayat untuk Dijkstra: skor blokir s_e naik saat terblokir dan meluruh terhadap waktu.*

### FR-26 · Edge

**Prioritas:** Sebaiknya · **Status:** Disetujui

Pemblokiran edge oleh operator pada rute aktif mulai berlaku ketika AGV menetapkan node sub-tujuan berikutnya. Bila ditandai mendesak, AGV berhenti, putar balik 180°, kembali ke node sebelumnya, dan menghitung ulang rute.

### FR-27 · Halangan

**Prioritas:** Sebaiknya · **Status:** Disetujui

Bila tidak ada rute, operator memilih: tunggu, kembali ke node asal (unloading di sana bila membawa payload), batalkan mission dan diam di tempat, atau ambil alih ke mode Manual. Bila operator tidak menjawab, AGV tetap diam dan alarm tetap aktif.

### FR-28 · Konfigurasi

**Prioritas:** Sebaiknya · **Status:** Disetujui

Parameter dibagi tiga kelas: (a) operasional, dapat diubah saat runtime tanpa kompilasi ulang dalam rentang normal; (b) di luar rentang normal termasuk kecepatan dan parameter safety, hanya di mode Maintenance dan setiap perubahan dicatat; (c) batas absolut (kecepatan maksimum fisik, batas arus, timeout safety) ditegakkan firmware STM32 dan tidak dapat diubah dari luar.

### FR-29 · Pose

**Prioritas:** Wajib · **Status:** Disetujui

Peta menyimpan arah (bearing) setiap edge di setiap node, sehingga AGV dapat menentukan orientasinya terhadap peta.

### FR-30 · Pose

**Prioritas:** Wajib · **Status:** Disetujui

Pose AGV terdiri dari node dan orientasi (edge yang dihadapi). Hanya node yang terdaftar di peta yang valid sebagai pose awal.

### FR-31 · Pose

**Prioritas:** Wajib · **Status:** Disetujui

AGV menyimpan pose terakhir yang terkonfirmasi ke penyimpanan non-volatile setiap kali node terkonfirmasi.

### FR-32 · Pose

**Prioritas:** Sebaiknya · **Status:** Disetujui

Saat dinyalakan, AGV memakai pose dari operator bila ada. Bila tidak ada, AGV memakai pose terakhir dan masuk mode verifikasi posisi dengan kecepatan dikurangi sampai node berikutnya terkonfirmasi.

### FR-33 · Pose

**Prioritas:** Wajib · **Status:** Disetujui

Dalam verifikasi posisi, AGV mencocokkan ID RFID node dan panjang edge yang ditempuh dengan peta. Bila tidak cocok, AGV berhenti dan meminta pose dari operator.

### FR-34 · Pose

**Prioritas:** Sebaiknya · **Status:** Disetujui

Bila AGV yang menyala terdeteksi dipindahkan atau diangkat (gerakan dari IMU atau encoder tanpa perintah), pose dinyatakan tidak valid dan AGV meminta pose dari operator.

### FR-35 · Pose

**Prioritas:** Sebaiknya · **Status:** Disetujui

Saat berjalan di edge lurus, heading AGV dikoreksi terhadap arah edge di peta. Odometri memakai jarak dari encoder dan sudut dari gyro; bias gyro diestimasi ulang setiap kali AGV diam.

$$
\Delta s = \frac{\Delta s_L + \Delta s_R}{2},\quad \Delta\theta = (\omega_{g} - b_g)\,\Delta t
$$

*Jarak dari encoder, sudut dari gyro (b_g = bias gyro).*

$$
x \mathrel{+}= \Delta s\cos\theta,\qquad y \mathrel{+}= \Delta s\sin\theta
$$

*Dead reckoning; di-snap ke koordinat node saat node terkonfirmasi.*

### FR-36 · Safety

**Prioritas:** Wajib · **Status:** Disetujui

Setelah E-stop atau fault di-reset, AGV tidak melanjutkan gerak atau mission apa pun tanpa perintah eksplisit dari operator.

### FR-37 · Baterai

**Prioritas:** Sebaiknya · **Status:** Disetujui

Status baterai tiga tingkat. Peringatan: mission berjalan diteruskan, mission baru ditolak. Rendah: AGV membandingkan energi untuk menyelesaikan mission dengan energi untuk kembali ke node asal mission, lalu memilih yang memungkinkan dengan cadangan energi. Kritis: berhenti terkontrol dan masuk mode Low Battery.

$$
E_{\text{butuh}} = e_{\text{m}} \sum_{e \in \text{rute}} \ell_e,\qquad \text{layak} \iff E_{\text{butuh}} + E_{\text{cad}} \le E_{\text{sisa}}
$$

*e_m = energi per meter hasil pengukuran T7; E_sisa dari coulomb counting INA226.*

### FR-38 · Mission

**Prioritas:** Sebaiknya · **Status:** Disetujui

Perintah pembatalan mission menyertakan tindakan lanjutan (unload di node tertentu, berhenti di node terdekat, atau kembali ke node asal). Bila tidak ada tindakan yang disertakan, AGV berhenti di node terdekat dan menunggu.

### FR-39 · MES

**Prioritas:** Wajib · **Status:** Disetujui

MES tetap menerima dan mengantrekan mission saat AGV tidak siap (fault, Manual, Maintenance, baterai peringatan atau lebih rendah), tetapi dispatch hanya dilakukan saat AGV berstatus Ready.

### FR-40 · Mode

**Prioritas:** Wajib · **Status:** Disetujui

Perpindahan mode hanya dapat dilakukan saat AGV diam, dihentikan lewat Pause atau Stop (bukan E-stop). Kembali ke Auto atau Semi-Auto mensyaratkan pose dikonfirmasi ulang.

### FR-41 · Halangan

**Prioritas:** Wajib · **Status:** Disetujui

Deteksi halangan memakai beberapa sensor jarak yang bersama-sama menutupi zona deteksi. Halangan dianggap ada bila salah satu sensor (logika OR) mendeteksinya di dalam zona secara konsisten selama beberapa pembacaan berturut-turut.

### FR-42 · MES

**Prioritas:** Wajib · **Status:** Disetujui

Setiap mission dicatat beserta waktu mulai, waktu setiap tahap, berat payload saat loading dan unloading, kejadian halangan dan rerouting, alarm, serta hasil akhirnya.

### FR-43 · Baterai

**Prioritas:** Sebaiknya · **Status:** Disetujui

Saat masuk mode Low Battery, HP dimatikan secara terkontrol sebelum dayanya diputus, dan supervisor (ESP32) tetap melaporkan status ke SCADA.

### FR-44 · Halangan

**Prioritas:** Wajib · **Status:** Disetujui

Saat mendekati node tujuan, panjang zona deteksi dapat dikurangi hingga batas minimum yang dihitung (PR-16). Deteksi halangan tidak pernah dinonaktifkan saat AGV bergerak.

### FR-45 · Halangan

**Prioritas:** Sebaiknya · **Status:** Disetujui

Pembacaan sensor halangan dinyatakan sebagai halangan jalur hanya bila heading AGV searah dengan edge dalam toleransi (OPEN-11). Saat heading tidak searah edge mana pun, pembacaan hanya dipakai untuk mencegah tabrakan dalam radius sapuan.

### FR-46 · Halangan

**Prioritas:** Sebaiknya · **Status:** Disetujui

Setelah berputar di node dan sebelum memasuki edge berikutnya, AGV memeriksa edge tersebut dengan sensor halangan. Bila ada halangan, aturan tunggu dan rerouting berlaku dari node itu.

### FR-47 · Navigasi

**Prioritas:** Wajib · **Status:** Disetujui

Setiap node memiliki tag RFID dengan ID unik untuk identitas, dan penanda garis (persimpangan atau garis tegak lurus) untuk posisi presisi.

### FR-48 · Termal

**Prioritas:** Wajib · **Status:** Disetujui

AGV memantau suhu minimal di driver motor dan pack baterai.

### FR-49 · Pose

**Prioritas:** Bonus · **Status:** Disetujui

Saat dinyalakan, AGV dapat memperkirakan edge yang dihadapi dari magnetometer (di kompartemen terpisah dari motor), dengan arah magnet setiap edge yang dikalibrasi di arena. Bila perkiraannya tidak meyakinkan, AGV meminta konfirmasi operator.

### FR-50 · Gerak

**Prioritas:** Sebaiknya · **Status:** Perlu disetujui ulang

AGV hanya berputar di tempat di node. Selama berputar, kecepatan sudut dibatasi supaya bumper samping masih bisa menghentikan AGV sebelum benda terdorong. Bumper samping yang tertekan saat berputar menghentikan putaran (SR-27).

$$
v_{\text{sudut}} = \omega R
$$

*Kecepatan sudut chassis saat zero-radius turn. Contoh ω = 0,5 rad/s, R = 0,212 m → 0,11 m/s di sudut chassis.*

**Catatan revisi 13 Nov:** Isi lama mewajibkan area sapuan diperiksa sebelum dan selama berputar. Tanpa sensor jarak samping (OPEN-07), area sapuan tidak bisa diperiksa sebelum kontak. Jarak bebas arena 30 cm (ENV-08) menjadi pengaman utamanya.

### FR-51 · Gerak

**Prioritas:** Wajib · **Status:** Disetujui

Di mode Auto dan Semi-Auto, AGV tidak bergerak mundur lebih dari 5 cm. Perpindahan arah yang lebih besar dilakukan dengan zero-radius turn.

### FR-52 · Semi-Auto

**Prioritas:** Sebaiknya · **Status:** Disetujui

Di mode Semi-Auto, operator mengisi antrean node. AGV mengambil node berikutnya dari antrean setiap kali mencapai node, lalu menjalankan edge ke node tersebut dengan line following tanpa perhitungan rute.

### FR-53 · Semi-Auto

**Prioritas:** Sebaiknya · **Status:** Disetujui

Di mode Semi-Auto, bila ada halangan, AGV berhenti dan menunggu keputusan operator. Tidak ada rerouting otomatis.

### FR-54 · Semi-Auto

**Prioritas:** Sebaiknya · **Status:** Disetujui

Validasi antrean dilakukan dua kali: saat node ditambahkan (pasangan node berurutan harus merupakan edge di peta) dan sesaat sebelum edge dijalankan (edge tidak terblokir). Bila validasi kedua gagal, AGV berhenti di node saat ini dan melapor.

### FR-55 · Semi-Auto

**Prioritas:** Sebaiknya · **Status:** Disetujui

Operator dapat menambahkan node ke akhir antrean saat AGV berjalan. Mengosongkan antrean membuat AGV berhenti di node berikutnya, bukan di tengah edge.

### FR-56 · Semi-Auto

**Prioritas:** Sebaiknya · **Status:** Disetujui

Bila antrean kosong, AGV berhenti di node saat ini dan menunggu.

### FR-57 · Semi-Auto

**Prioritas:** Sebaiknya · **Status:** Disetujui

Isi antrean dan node yang sedang dituju ditampilkan di SCADA.

### FR-58 · Mode

**Prioritas:** Wajib · **Status:** Disetujui

Mission dari MES hanya dapat dijalankan di mode Auto. Mode Semi-Auto hanya untuk pengujian dan tidak menerima mission dari MES.

### FR-59 · MES

**Prioritas:** Sebaiknya · **Status:** Perlu disetujui ulang

MES memperkirakan waktu mission dari rute dan memperbarui perkiraan dengan rata-rata waktu tempuh historis setiap edge.

$$
\hat{t}_{\text{mission}} = \sum_{e \in \text{rute}} \bar{t}_e + t_{\text{putar}} + t_{\text{loading}}
$$

*Statistik per edge dipakai ulang untuk rute apa pun, termasuk hasil rerouting.*

**Catatan:** Sebelum edge punya minimal 3 sampel, waktu tempuhnya dihitung dari teori (panjang ÷ `v_edge` (PR-02) + 0,75 s per node + waktu putar), lalu dikalibrasi dengan rata-rata bergerak (EWMA, α = 0,2). Rumus lengkap di Kontrak Protokol AGV bagian 11.

**Catatan revisi 13 Nov:** Acuan Performance di KPI memakai waktu teoretis tetap atau waktu dari simulasi Unity per edge, bukan ETA yang dikalibrasi EWMA dari waktu aktual (kalau tidak, Performance mendekati 100 % dengan sendirinya).

### FR-60 · Navigasi

**Prioritas:** Wajib · **Status:** Disetujui

Setelah berputar di node, AGV hanya menerima garis yang terdeteksi bila heading-nya berada dalam toleransi terhadap arah edge yang dituju (OPEN-11).

### FR-61 · Termal

**Prioritas:** Wajib · **Status:** Disetujui

AGV dilengkapi pendingin aktif (kipas) yang mengalirkan udara melewati driver motor, regulator, dan HP. Kipas dijauhkan dari magnetometer dan tidak mengambil udara dari dekat lantai.

### FR-62 · MES

**Prioritas:** Bonus · **Status:** Disetujui

MES mendeteksi anomali dari data operasional (arus motor, suhu driver dan baterai, waktu tempuh per edge, frekuensi halangan) dan menampilkannya sebagai peringatan saran di MES/SCADA, misalnya arus motor naik signifikan dibanding rata-rata atau edge makin lambat. Modul ini tidak pernah mengendalikan AGV, dan sistem berjalan normal bila modul dimatikan.

**Catatan:** Metode awal: z-score terhadap rata-rata bergerak; pengembangan: isolation forest. Dikerjakan setelah semua requirement wajib stabil.

### FR-63 · MES

**Prioritas:** Bonus · **Status:** Disetujui

MES dapat memperkirakan waktu mission dengan model regresi (fitur: panjang rute, jumlah belokan, berat payload, tingkat baterai) sebagai alternatif EWMA, dan menampilkan perbandingan akurasi keduanya (rata-rata galat absolut).

**Catatan:** EWMA (FR-59) tetap menjadi metode utama; regresi hanya dipakai bila galatnya lebih kecil pada data uji.

### FR-64 · MES

**Prioritas:** Wajib · **Status:** Disetujui

Setiap mission menyimpan agregat operasional sejak mission pertama: arus rata-rata dan puncak per motor, suhu maksimum driver dan baterai, energi terpakai, waktu tempuh per edge, jumlah halangan dan reroute, berat payload, dan tingkat baterai awal dan akhir.

**Catatan:** Wajib walaupun FR-62 dan FR-63 bonus: tanpa data sejak awal, model di akhir tidak punya bahan.

## Bagian 4 · Kebutuhan performa

Seberapa baik. Setiap angka punya dasar dan tes verifikasi.

### PR-01 · Kecepatan maksimum

**Prioritas:** Wajib · **Status:** Perlu disetujui ulang

0,15 m/s.

**Catatan:** Dasar: N20 71 rpm, roda Ø60 mm, headroom ±1,5× (PR-13). Verifikasi: T4.

**Catatan revisi 13 Nov:** Nilai lama 0,25 m/s untuk JGB37-520. Usulan OPEN-19.

### PR-02 · Kecepatan operasi

**Prioritas:** Wajib · **Status:** Perlu disetujui ulang

0,12 m/s di edge; 0,06 m/s saat mendekati node.

**Catatan:** Dasar: akurasi deteksi node dan berhenti. Verifikasi: N2.

**Catatan revisi 13 Nov:** Nilai lama 0,2 / 0,1 m/s. Usulan OPEN-19. Waktu teoretis per edge 100 cm berubah dari 5,0 s menjadi ±8,3 s.

### PR-03 · Kecepatan putar

**Prioritas:** Wajib · **Status:** Disetujui

Zero-radius turn ≥ 1,0 rad/s.

**Catatan:** Putar 90° ≈ 1,5 s. Verifikasi: T3, N4.

### PR-04 · Akselerasi dan deselerasi normal

**Prioritas:** Wajib · **Status:** Disetujui

0,5 m/s².

$$
a_{\text{geser}} = \mu g \approx 0{,}3 \times 9{,}81 \approx 2{,}9\ \text{m/s}^2
$$

*Payload mulai bergeser (kardus di tray, μ ≈ 0,3). Margin hampir 6×.*

$$
a_{\text{guling}} = g\,\frac{b/2}{h_{cm}}
$$

*Batas terguling barang (b = lebar alas, h = tinggi pusat massa). Kotak 10 cm, h = 7,5 cm → ≈ 6,5 m/s².*

**Catatan:** Verifikasi: T4.

### PR-05 · Deselerasi darurat

**Prioritas:** Wajib · **Status:** Disetujui

1,0 m/s² (halangan, perintah hilang).

**Catatan:** Masih aman untuk payload. Verifikasi: T5.

### PR-06 · Jarak berhenti

**Prioritas:** Wajib · **Status:** Disetujui

≤ 10 cm dari kecepatan maksimum.

$$
d_{\text{henti}} = v\,t_r + \frac{v^2}{2a} = 0{,}15(0{,}2) + \frac{0{,}15^2}{2(1{,}0)} = 4{,}1\ \text{cm} \;\rightarrow\; \lceil 4{,}1 \rceil_{10} = 10\ \text{cm}
$$

*t_r = waktu respons, a = deselerasi darurat.*

**Catatan:** Verifikasi: T5, T6.

**Catatan revisi 13 Nov:** Dihitung ulang untuk v = 0,15 m/s (PR-01). Batas ≤ 10 cm tidak berubah.

### PR-07 · Penyimpangan lurus tanpa garis

**Prioritas:** Wajib · **Status:** Disetujui

≤ 5 cm per 2 m.

**Catatan:** Menguji kekakuan chassis dan kontrol roda. Verifikasi: T2.

### PR-08 · Error jarak odometri

**Prioritas:** Wajib · **Status:** Disetujui

≤ 3%.

**Catatan:** Dipakai untuk verifikasi panjang edge (FR-33). Verifikasi: T2.

### PR-09 · Error putar 90° berbasis gyro

**Prioritas:** Wajib · **Status:** Disetujui

≤ 5° per putaran, setelah kalibrasi scale factor.

**Catatan:** Verifikasi: T3.

### PR-10 · Penyimpangan saat line following

**Prioritas:** Wajib · **Status:** Disetujui

≤ ±1,5 cm dari garis.

**Catatan:** Verifikasi: N1.

### PR-11 · Akurasi berhenti di node

**Prioritas:** Wajib · **Status:** Disetujui

±2 cm memanjang, ±1 cm lateral.

**Catatan:** Cukup untuk loading manual. Verifikasi: N2.

### PR-12 · Payload maksimum

**Prioritas:** Wajib · **Status:** Perlu disetujui ulang

1 kg.

**Catatan:** Verifikasi: T2–T7.

**Catatan revisi 13 Nov:** Nilai lama 2 kg. Usulan OPEN-18.

### PR-13 · Massa total

**Prioritas:** Wajib · **Status:** Perlu disetujui ulang

≤ 2,5 kg termasuk payload (batas keras).

$$
F = m g C_{rr} + m a + m g \sin\alpha = 2{,}5(9{,}81)(0{,}03) + 2{,}5(0{,}5) + 2{,}5(9{,}81)\sin 1^\circ \approx 2{,}4\ \text{N}
$$

*Gaya tarik total, C_rr = 0,03, kemiringan 1°.*

$$
\tau_{\text{motor}} = \frac{F\,r}{2}\cdot SF = \frac{2{,}4 \times 0{,}030}{2}\cdot 2 \approx 0{,}072\ \text{N·m} \approx 0{,}74\ \text{kgf·cm}
$$

*Torque per motor, roda Ø60 mm, SF 2.*

$$
n = \frac{v}{\pi D}\cdot 60 = \frac{0{,}15}{\pi(0{,}060)}\cdot 60 \approx 48\ \text{rpm}
$$

*Kecepatan roda; N20 71 rpm memberi headroom ±1,5×.*

**Catatan:** Dipakai untuk semua perhitungan drive dan pengereman. Verifikasi: timbang (inspeksi) dan analisis drive. Bandingkan 0,74 kgf·cm dengan torsi rated N20 dari penjual (bukan torsi stall).

**Catatan revisi 13 Nov:** Nilai lama ≤ 7 kg (τ ≈ 2,2 kgf·cm, n ≈ 73 rpm, roda 65 mm). Usulan OPEN-18.

### PR-14 · Runtime

**Prioritas:** Wajib · **Status:** Disetujui

≥ 60 menit operasi kontinu.

$$
t_{\text{run}} = \frac{E_{\text{pakai}}}{\bar{P}}
$$

*Ēnergi rata-rata dari INA226 selama T7.*

**Catatan:** Verifikasi: T7, S13.

### PR-15 · Step atau celah lantai

**Prioritas:** Wajib · **Status:** Disetujui

≤ 5 mm.

**Catatan:** Verifikasi: inspeksi arena, N1.

### PR-16 · Panjang zona deteksi halangan

**Prioritas:** Wajib · **Status:** Disetujui

Diukur dari sisi depan AGV. Minimum dihitung dari rumus; nilai awal 35 cm.

$$
d_{\text{zona}} = \left\lceil 1{,}5\left(v\,t_r + \frac{v^2}{2a}\right) + (R - L) \right\rceil_{10}
$$

*SF 1,5 terhadap jarak berhenti, ditambah jarak putar.*

$$
R = \sqrt{15^2 + 15^2} \approx 21{,}2\ \text{cm},\quad R - L = 21{,}2 - 15 = 6{,}2\ \text{cm}
$$

*Poros roda di tengah chassis 30 × 30 cm.*

$$
d_{\text{zona}} = \lceil 1{,}5(4{,}1) + 6{,}2 \rceil_{10} = \lceil 12{,}4 \rceil_{10} = 20\ \text{cm}
$$

*Batas minimum. Nilai awal 35 cm dipilih konservatif.*

**Catatan:** Verifikasi: analisis + N5.

**Catatan revisi 13 Nov:** Dihitung ulang untuk v = 0,15 m/s. Minimum tetap 20 cm, nilai awal tetap 35 cm.

### PR-17 · Bentuk zona deteksi

**Prioritas:** Wajib · **Status:** Disetujui

Persegi panjang selebar AGV ditambah margin; tinggi dari dekat lantai sampai tinggi maksimal AGV. Pembacaan di luar zona diabaikan.

**Catatan:** Verifikasi: N5.

### PR-18 · Periode pembaruan zona

**Prioritas:** Wajib · **Status:** Disetujui

Seluruh zona diperbarui ≤ 100 ms; nilai ini dipakai sebagai t_r pada PR-16.

**Catatan:** Verifikasi: N5.

### PR-19 · Waktu tunggu sebelum rerouting

**Prioritas:** Sebaiknya · **Status:** Disetujui

Default 10–15 s, dapat dikonfigurasi tanpa kompilasi ulang.

**Catatan:** Verifikasi: S2.

### PR-20 · Latency perintah end-to-end

**Prioritas:** Wajib · **Status:** Disetujui

p95 ≤ 100 ms, packet loss ≤ 1%.

**Catatan:** Verifikasi: C1.

### PR-21 · Frekuensi telemetri ke SCADA

**Prioritas:** Wajib · **Status:** Disetujui

5–10 Hz.

**Catatan:** Verifikasi: S9.

### PR-22 · Waktu pulih setelah daya logika kembali

**Prioritas:** Sebaiknya · **Status:** Disetujui

≤ 90 s.

**Catatan:** Verifikasi: C5.

### PR-23 · Akurasi load cell

**Prioritas:** Wajib · **Status:** Disetujui

±20 g saat diam; kapasitas sensor ≥ 2,5 × payload maksimum.

**Catatan:** Verifikasi: N8.

### PR-24 · Waktu pembacaan berat stabil

**Prioritas:** Wajib · **Status:** Disetujui

≤ 2 s setelah AGV berhenti atau barang diletakkan.

**Catatan:** Verifikasi: N8.

### PR-25 · Respons sensor batas tray

**Prioritas:** Sebaiknya · **Status:** Perlu disetujui ulang

AGV mulai melambat ≤ 100 ms setelah batas terlewati.

**Catatan:** Verifikasi: N8.

**Catatan revisi 13 Nov:** Ditunda bersama FR-16; tidak ada sensor batas tray.

### PR-26 · Pengukuran posisi lateral garis

**Prioritas:** Wajib · **Status:** Disetujui

Resolusi ≤ 2 mm, rentang minimal ±4 cm.

$$
\hat{x} = \frac{\sum_i w_i\,x_i}{\sum_i w_i}
$$

*Posisi garis dari rata-rata berbobot pembacaan sensor (w_i = kegelapan, x_i = posisi sensor).*

**Catatan:** Baseline: array IR analog 8 kanal (output AO), pitch 10–12 mm, kalibrasi min/max per kanal sebelum dipakai. Verifikasi: N1.

### PR-27 · Zona pemantauan saat berputar

**Prioritas:** Sebaiknya · **Status:** Perlu disetujui ulang

Tidak ada pemantauan sebelum kontak. Radius sapuan putar 30 cm dari titik tengah poros roda dipakai sebagai jarak bebas arena (ENV-08), dan bumper samping menghentikan putaran saat kontak (FR-50).

$$
r_{\text{putar}} = \lceil R + d_c \rceil_{10} = \lceil 21{,}2 + 5 \rceil_{10} = 30\ \text{cm}
$$

*d_c = jarak cadangan 5 cm.*

**Catatan:** Verifikasi: N7.

**Catatan revisi 13 Nov:** Isi lama mensyaratkan zona dipantau sensor. Lihat OPEN-07.

### PR-28 · Beban pada roda penggerak

**Prioritas:** Wajib · **Status:** Disetujui

Minimal 35% berat total bertumpu pada kedua roda penggerak, termasuk saat satu caster menginjak sambungan atau step lantai (PR-15).

$$
N_{\text{drive}} \ge SF\cdot\frac{F}{\mu} = 2\cdot\frac{6{,}8}{0{,}6} \approx 22{,}7\ \text{N} \approx 33\%\ \text{dari}\ 7(9{,}81)\ \text{N}
$$

*F = gaya dorong total (PR-13), μ ≈ 0,6 roda karet.*

**Catatan:** Komponen terberat (baterai) di atas poros roda penggerak. Verifikasi: timbang beban per roda (inspeksi) + T2.

**Catatan revisi 13 Nov:** Dengan PR-13 baru: N_drive ≥ 2 · 2,4 / 0,6 ≈ 8 N, ±33 % dari 2,5 · 9,81 N. Syarat ≥ 35 % tetap.

### RUL-01 · Aturan pembulatan

**Prioritas:** Wajib · **Status:** Disetujui

Nilai jarak safety hasil perhitungan dibulatkan ke atas ke kelipatan 10 cm terdekat. Pembulatan hanya diterapkan pada hasil akhir.

$$
\lceil x \rceil_{10} = 10\left\lceil \frac{x}{10} \right\rceil
$$

*x dalam cm.*

## Bagian 5 · Kebutuhan safety

Apa yang terjadi saat sesuatu salah. Keadaan aman: SAFE_STOP (berhenti terkontrol lalu driver dinonaktifkan, logika tetap hidup), E_STOP (daya motor diputus hardware, firmware FAULT), LOCKED (driver nonaktif saat loading).

### SR-01 · Prinsip

**Prioritas:** Wajib · **Status:** Disetujui

Setiap kegagalan yang tidak dikenali dianggap tidak aman: AGV masuk SAFE_STOP.

### SR-02 · Prinsip

**Prioritas:** Wajib · **Status:** Disetujui

Keputusan safety diambil di lapisan serendah mungkin. Real-time controller dan hardware tidak bergantung pada HP atau jaringan untuk menghentikan AGV.

### SR-03 · Prinsip

**Prioritas:** Wajib · **Status:** Disetujui

AGV tidak pernah melanjutkan gerak secara otomatis setelah fault, E-stop, atau link pulih.

### SR-04 · Prinsip

**Prioritas:** Wajib · **Status:** Disetujui

Semua fungsi safety aktif di semua mode, kecuali yang secara eksplisit disebut lain untuk mode Maintenance.

### SR-05 · Prinsip

**Prioritas:** Wajib · **Status:** Disetujui

Setiap fault dicatat beserta waktu, jenis, state, dan posisi.

### SR-10 · Fault

**Prioritas:** Wajib · **Status:** Perlu disetujui ulang

E-stop ditekan → koil relay daya motor diputus sehingga daya motor terputus (hardware), E_STOP; status kutub kedua saklar E-stop dibaca langsung oleh F401 (`E_STOP_IN`, PC10). Reset: tombol dilepas + perintah operator.

**Catatan revisi 13 Nov:** MCP23017 tidak dipakai (OPEN-06).

### SR-11 · Fault

**Prioritas:** Wajib · **Status:** Disetujui

Perintah ke STM32 berhenti datang > 200 ms → deselerasi darurat → SAFE_STOP.

### SR-12 · Fault

**Prioritas:** Wajib · **Status:** Disetujui

Heartbeat HP hilang > 500 ms (dideteksi ESP32) → SAFE_STOP lewat jalur GPIO, alarm ke SCADA.

### SR-13 · Fault

**Prioritas:** Wajib · **Status:** Disetujui

STM32 hang → watchdog internal (~100 ms) mereset; driver otomatis nonaktif saat reset; ESP32 mendeteksi heartbeat STM32 hilang (200 ms) dan menahan SAFE_STOP.

### SR-14 · Fault

**Prioritas:** Wajib · **Status:** Disetujui

ESP32 hang → watchdog internal ESP32; STM32 tidak menerima perintah sehingga SR-11 berlaku.

### SR-15 · Fault

**Prioritas:** Wajib · **Status:** Disetujui

Halangan di zona → deselerasi darurat dan tunggu (FR-17). Lanjut otomatis bila halangan hilang (FR-18).

### SR-16 · Fault

**Prioritas:** Wajib · **Status:** Perlu disetujui ulang

Bumper tertekan → enable motor diputus hardware (rantai NC ke 74HCT08), F401 membaca statusnya langsung (`BUMPER_IN`, PC11) beserta sisi yang tertekan (OPEN-20), lalu masuk FAULT. Reset oleh operator.

### SR-17 · Fault

**Prioritas:** Sebaiknya · **Status:** Perlu disetujui ulang

Ditunda bersama FR-16 (tidak ada sensor batas tray).

### SR-18 · Fault

**Prioritas:** Wajib · **Status:** Perlu disetujui ulang

Payload > batas PR-12 → AGV menolak bergerak sampai barang dikurangi.

### SR-19 · Fault

**Prioritas:** Wajib · **Status:** Disetujui

Baterai peringatan, rendah, kritis → FR-37 dan FR-43. Threshold: OPEN-02. Batas kritis harus jauh di atas UVP BMS.

### SR-20 · Fault

**Prioritas:** Wajib · **Status:** Disetujui

Arus motor berlebih → motor dinonaktifkan, FAULT. Threshold: OPEN-05.

### SR-21 · Fault

**Prioritas:** Wajib · **Status:** Disetujui

Suhu peringatan → mission baru ditolak; suhu kritis → SAFE_STOP. Threshold: OPEN-03, OPEN-04. Threshold harus berjarak cukup dari suhu ruang 38 °C (ENV-01).

### SR-21a · Fault

**Prioritas:** Sebaiknya · **Status:** Disetujui

Kegagalan pendinginan terdeteksi, minimal melalui kenaikan suhu yang melewati threshold peringatan.

### SR-22 · Fault

**Prioritas:** Wajib · **Status:** Disetujui

Sensor halangan tidak memberi data dalam 2 × periode pembaruan (200 ms), termasuk mux I²C macet → SAFE_STOP, alarm fault sensor.

### SR-22a · Fault

**Prioritas:** Wajib · **Status:** Disetujui

HC-SR04 berstatus sensor pelengkap, karena tidak bisa membedakan 'tidak ada benda' dan 'sensor rusak'. Sensor ToF harus mampu memenuhi PR-16 dan PR-17 sendiri.

### SR-23 · Fault

**Prioritas:** Sebaiknya · **Status:** Disetujui

Encoder tidak cocok dengan perintah (PWM tinggi, encoder ≈ 0 selama > 300 ms) atau dengan gyro (selisih yaw rate melewati threshold) → SAFE_STOP, alarm.

### SR-24 · Fault

**Prioritas:** Wajib · **Status:** Disetujui

Garis hilang di mode Auto/Semi-Auto lebih dari batas jarak → SAFE_STOP, alarm. Batas jarak adalah parameter safety (default 5 cm), hanya dapat diubah di mode Maintenance.

### SR-25 · Fault

**Prioritas:** Wajib · **Status:** Disetujui

ID RFID tidak sesuai harapan → berhenti, minta pose (FR-33).

### SR-26 · Fault

**Prioritas:** Sebaiknya · **Status:** Perlu disetujui ulang

AGV diangkat atau dipindahkan (IMU dan encoder) → motor dinonaktifkan, pose tidak valid (FR-34).

### SR-27 · Fault

**Prioritas:** Sebaiknya · **Status:** Perlu disetujui ulang

Bumper samping tertekan saat berputar → putaran berhenti, FAULT, alarm `BUMPER` dengan sisi. Reset oleh operator.

**Catatan revisi 13 Nov:** Isi lama: area sapuan terhalang → tidak berputar; lanjut otomatis bila bersih. Bumper tidak bisa memeriksa sebelum kontak (OPEN-07).

### SR-28 · Fault

**Prioritas:** Wajib · **Status:** Disetujui

Tegangan logika turun → brown-out reset STM32; driver otomatis nonaktif.

### SR-29 · Fault

**Prioritas:** Wajib · **Status:** Disetujui

Link HP ↔ SCADA putus lebih dari batas waktu (OPEN-12) → SAFE_STOP. ESP32 melaporkan alarm lewat jalurnya sendiri. Setelah link pulih, AGV diam sampai ada perintah operator.

### SR-30 · Hardware

**Prioritas:** Wajib · **Status:** Perlu disetujui ulang

E-stop berupa saklar merah berkunci yang mudah dijangkau (tombol jamur latching, atau saklar rocker DPDT ON-OFF), memutus daya motor langsung tanpa software. Posisi "jalan" adalah kontak tertutup, sehingga kabel putus juga menghentikan AGV. Kutub 1 seri dengan koil relay; kutub 2 ke `E_STOP_IN` F401.

**Catatan revisi 13 Nov:** Isi lama hanya mengizinkan tombol jamur. Yang tersedia saklar rocker DPDT merah rating DC ≥ 10 A.

### SR-31 · Hardware

**Prioritas:** Wajib · **Status:** Disetujui

E-stop tidak memutus daya logika (HP, ESP32, STM32, sensor).

### SR-32 · Hardware

**Prioritas:** Wajib · **Status:** Disetujui

Pin enable driver motor default nonaktif (pull-down): saat MCU reset, hang, atau belum selesai boot, motor tidak bisa bergerak.

### SR-33 · Hardware

**Prioritas:** Wajib · **Status:** Disetujui

ESP32 memiliki jalur hardware ke enable driver yang dapat menonaktifkan motor tanpa bergantung pada STM32.

### SR-34 · Hardware

**Prioritas:** Wajib · **Status:** Disetujui

Fuse utama di dekat terminal baterai; BMS sebagai proteksi terakhir, bukan mekanisme operasi normal. Hierarki: software cutoff → limit arus STM32 → timeout → SAFE_STOP ESP32 → E-stop → fuse → BMS.

### SR-37 · Hardware

**Prioritas:** Sebaiknya · **Status:** Disetujui

Daya per subsistem dapat diisolasi: DIP switch hanya membawa sinyal logika ke gate MOSFET/load switch high-side, bukan arus beban. Gate memiliki resistor pull ke keadaan aman. Jalur sinyal antar-modul yang rail-nya dapat dimatikan terpisah diberi resistor seri (±1 kΩ) untuk mencegah back-powering. Saklar utama mekanis dengan rating arus total memutus seluruh sistem dan terpisah dari E-stop.

### SR-35 · Mode

**Prioritas:** Sebaiknya · **Status:** Perlu disetujui ulang

Di mode Manual, kecepatan maksimum 0,10 m/s. Saat pengujian dapat dinaikkan di mode Maintenance, tetap di bawah batas absolut firmware.

**Catatan revisi 13 Nov:** Nilai lama 0,15 m/s, di atas `v_max` baru. Usulan OPEN-19.

### SR-36 · Mode

**Prioritas:** Sebaiknya · **Status:** Disetujui

Di mode Maintenance, parameter safety dapat diubah dan setiap perubahan dicatat. Batas absolut firmware tetap tidak dapat diubah.

## Bagian 6 · Lingkungan

Tempat AGV beroperasi.

### ENV-01

**Prioritas:** Wajib · **Status:** Disetujui

AGV beroperasi normal di dalam ruangan pada suhu hingga 38 °C. Kondisi ruang demo belum diketahui; desain mengasumsikan ruangan tanpa pendingin.

### ENV-02

**Prioritas:** Wajib · **Status:** Disetujui

Arena tidak terkena sinar matahari langsung. Pencahayaan dari lampu ruangan.

### ENV-03

**Prioritas:** Wajib · **Status:** Disetujui

Arena diletakkan di lantai keras dan rata dengan kemiringan maksimal 1°.

### ENV-04

**Prioritas:** Wajib · **Status:** Disetujui

Layout arena: grid 3 × 3 dengan 9 node (A–I) dan 12 edge masing-masing 100 cm; area jalur 200 × 200 cm, node terluar 40 cm dari tepi permukaan arena sehingga permukaan 280 × 280 cm. Node A di koordinat (40, 40) cm dari sudut kiri bawah. Stasiun di sudut (A, C, G, I), pertigaan di B, D, F, H, perempatan di E. Tie-break rute sama panjang: belokan paling sedikit, lalu ID node terkecil.

### ENV-05a

**Prioritas:** Wajib · **Status:** Disetujui

Fase 1 diuji di lantai ubin 30 × 30 cm. Mulai line following (fase 2), arena memakai spanduk doff atau karton duplex dengan lakban hitam.

### ENV-05

**Prioritas:** Wajib · **Status:** Disetujui

Permukaan arena rata dan terpasang tetap ke lantai, tanpa lipatan atau gelombang. Sambungan, bila ada, memiliki step ≤ 5 mm. Permukaan atas tidak mengkilap, dan kontras garis–latar telah diverifikasi dengan sensor garis yang dipakai.

### ENV-06

**Prioritas:** Wajib · **Status:** Disetujui

Garis jalur memakai lakban hitam dengan lebar seragam, ditetapkan sebelum desain sensor garis difinalkan (OPEN-08).

### ENV-07

**Prioritas:** Wajib · **Status:** Disetujui

Setiap node memiliki tag RFID unik tepat di titik node (boleh di bawah permukaan arena) dan penanda garis untuk posisi presisi.

### ENV-08

**Prioritas:** Wajib · **Status:** Disetujui

Benda tetap dan tepi arena berjarak minimal radius sapuan putar + jarak cadangan dari garis tengah jalur, dibulatkan ke kelipatan 10 cm. Nilai saat ini: 30 cm.

$$
c_{\text{lat}} = \lceil R + d_c \rceil_{10} = \lceil 21{,}2 + 5 \rceil_{10} = 30\ \text{cm}
$$

### ENV-09

**Prioritas:** Wajib · **Status:** Disetujui

Pada node ujung, benda tetap dan tepi arena berjarak minimal 40 cm dari titik node di arah gerak.

$$
c_{\text{depan}} = \left\lceil \tfrac{W}{2} + d_{\text{zona,min}} \right\rceil_{10} = \lceil 15 + 20 \rceil_{10} = 40\ \text{cm}
$$

### ENV-10

**Prioritas:** Wajib · **Status:** Disetujui

Stasiun loading dan unloading ditempatkan di samping jalur, bukan di ujung jalur.

### ENV-11

**Prioritas:** Wajib · **Status:** Disetujui

Komunikasi memakai access point khusus di dekat arena dengan SSID dan kanal tetap. Jaringan kampus tidak digunakan.

### ENV-12

**Prioritas:** Sebaiknya · **Status:** Disetujui

Kekuatan sinyal Wi-Fi HP diukur dan dicatat di seluruh area arena dengan AP yang dipakai saat demo.

### ENV-13

**Prioritas:** Bonus · **Status:** Disetujui

Arah magnet setiap edge dikalibrasi di lokasi arena. Bila arena dipindahkan, kalibrasi diulang.

### ENV-14

**Prioritas:** Wajib · **Status:** Disetujui

Selama mode Auto, hanya operator dan mahasiswa yang melakukan loading atau unloading yang boleh berada di dalam arena, dan hanya di stasiun.

### ENV-15

**Prioritas:** Wajib · **Status:** Disetujui

Jarak antara garis tengah jalur yang tidak terhubung minimal yang lebih besar dari jangkauan array saat berjalan dan radius sapuan array saat berputar, ditambah setengah lebar lakban dan jarak cadangan, dibulatkan ke kelipatan 10 cm. Nilai awal: 20 cm. Bila ada rak di antara jalur, ENV-08 berlaku untuk masing-masing jalur.

$$
s_{\text{jalur}} = \left\lceil \max\!\left(\tfrac{w_a}{2} + e_{\max},\ \sqrt{x_a^2 + \left(\tfrac{w_a}{2}\right)^2}\right) + \tfrac{w_l}{2} + d_c \right\rceil_{10}
$$

*w_a = lebar array, e_max = penyimpangan maksimal yang ditoleransi, x_a = jarak array ke poros roda, w_l = lebar lakban.*

## Bagian 7 · Interface

Apa saja yang terhubung dan aturan di setiap sambungan.

### IF-01 · Internal

**Prioritas:** Wajib · **Status:** Disetujui

HP ↔ ESP32: USB CDC atau Wi-Fi UDP (OPEN-13). Frame biner dengan sequence number dan CRC; heartbeat dua arah; timeout sesuai SR-12.

### IF-02 · Internal

**Prioritas:** Wajib · **Status:** Disetujui

ESP32 ↔ STM32: UART. Frame biner dengan sequence number dan CRC; perintah dikirim minimal 20 Hz; heartbeat STM32 ke ESP32 (SR-13).

### IF-03 · Internal

**Prioritas:** Wajib · **Status:** Disetujui

Enable driver motor: motor hanya aktif bila ESP32, STM32, dan E-stop sama-sama mengizinkan (SR-32, SR-33).

### IF-04 · Internal

**Prioritas:** Wajib · **Status:** Perlu disetujui ulang

Sensor real-time (IR, encoder, ToF, RFID, IMU, INA) dihubungkan ke STM32F401. Sensor housekeeping (tegangan, NTC, HX711, HC-SR04P) dan LED status (ULN2803) di STM32F103. Tombol power dan volume-down HP dikendalikan ESP32 lewat PC817. ESP32 menjadi pusat UART bintang ke F401 dan F103, sekaligus watchdog keduanya (NRST, BOOT0). Aksi safety dilakukan di hardware: enable motor = AND (74HCT08) dari EN F401, SAFE_OK ESP32 (gelombang kotak lewat pompa muatan), dan rantai bumper NC; E-stop memutus koil relay daya motor. Status bumper dan E-stop dibaca langsung oleh F401.

**Catatan:** Diperbarui mengikuti alokasi pin (dokumen Arsitektur Elektronik AGV).

**Catatan revisi 13 Nov:** Isi lama memakai LED WS2812B dari ESP32 dan membaca bumper/E-stop lewat expander.

### IF-05 · Internal

**Prioritas:** Wajib · **Status:** Perlu disetujui ulang

Alokasi pin terpilih: STM32F401RET6 untuk kontrol real-time (IR langsung ke ADC1, dua timer encoder, dua timer PWM, I2C1 untuk INA/IMU, I2C2 untuk ToF), STM32F103C6T6 untuk housekeeping (CD74HC4067 sebagai pemeriksa tegangan), dan ESP32-S3 sebagai hub UART, watchdog, dan jembatan HP. Kriteria tetap: pin muat dengan cadangan, IR ≥ 200 sampel/s, bus I²C safety tidak padat, biaya masuk anggaran.

**Catatan revisi 13 Nov:** Isi lama berisi alternatif A–E untuk Black Pill F411. Lihat OPEN-06.

### IF-10 · Eksternal

**Prioritas:** Wajib · **Status:** Disetujui

HP ↔ MES/SCADA lewat MQTT dengan topik terpisah untuk telemetri, mission, status mission, perintah supervisory, alarm, dan konfigurasi.

### IF-11 · Eksternal

**Prioritas:** Sebaiknya · **Status:** Disetujui

ESP32 ↔ SCADA lewat MQTT dengan Wi-Fi ESP32 sendiri, sebagai jalur independen saat HP mati atau mode Low Battery.

### IF-12 · Eksternal

**Prioritas:** Wajib · **Status:** Disetujui

Laptop ↔ ESP32 langsung lewat Wi-Fi untuk maintenance dan pengujian tanpa HP.

### IF-13 · Eksternal

**Prioritas:** Wajib · **Status:** Disetujui

Peta arena berupa file bersama dengan nomor versi. Node: ID, koordinat, UID RFID, jenis (persimpangan, stasiun, ujung), arah magnet. Edge: node asal dan tujuan, panjang, arah di kedua ujung, status blokir.

### IF-14 · Eksternal

**Prioritas:** Sebaiknya · **Status:** Disetujui

Parameter konfigurasi diubah lewat SCADA mengikuti tiga kelas FR-28.

### IF-15 · Eksternal

**Prioritas:** Wajib · **Status:** Disetujui

Broker MQTT mewajibkan autentikasi; hanya MES dan SCADA yang boleh mengirim mission dan perintah ke AGV.

### IF-16 · Eksternal

**Prioritas:** Wajib · **Status:** Disetujui

Deployment server bebas (lokal, internet, atau gabungan) dengan syarat: (a) memenuhi PR-20, diverifikasi dengan C1 di jaringan demo; (b) ESP32 dapat menjangkau broker tanpa klien VPN; (c) memenuhi IF-15; (d) data mission dan log tidak hilang saat koneksi ke server pusat terputus sementara.

### IF-20 · Aturan

**Prioritas:** Wajib · **Status:** Disetujui

Daftar state AGV, state mission, jenis alarm, dan jenis perintah didefinisikan sekali dan dipakai sama persis oleh firmware, HP, MES, dan SCADA.

### IF-21 · Aturan

**Prioritas:** Sebaiknya · **Status:** Disetujui

Setiap pesan membawa versi skema. AGV menolak mission bila versi peta di MES berbeda dari versi di HP.

### IF-22 · Aturan

**Prioritas:** Wajib · **Status:** Disetujui

Mission dan perintah supervisory punya ID unik dan wajib dibalas konfirmasi diterima atau ditolak beserta alasan. Perintah dengan ID sama tidak dijalankan dua kali.

### IF-23 · Aturan

**Prioritas:** Wajib · **Status:** Disetujui

Semua besaran dalam satuan SI. Peta memakai satu sistem koordinat arena yang tetap (titik asal, arah sumbu, satuan sudut).

### IF-24 · Aturan

**Prioritas:** Sebaiknya · **Status:** Disetujui

HP, ESP32, dan server memakai waktu yang disinkronkan (NTP). STM32 memakai waktu relatif dan sequence number.

### IF-30 · Fisik

**Prioritas:** Wajib · **Status:** Disetujui

Tombol E-stop mudah dijangkau dari sisi mana pun.

### IF-31 · Fisik

**Prioritas:** Wajib · **Status:** Disetujui

Konektor pengisian baterai dan saklar utama dapat diakses tanpa membongkar casing.

### IF-32 · Fisik

**Prioritas:** Sebaiknya · **Status:** Perlu disetujui ulang

Lampu status di AGV (8 LED lewat ULN2803, dikendalikan F103): hijau (siap/berjalan), kuning (menunggu/loading/peringatan), merah (fault/E-stop), dan buzzer singkat sebelum AGV mulai bergerak.

## Bagian 8 · Verifikasi

Setiap requirement punya cara pembuktian. Requirement tanpa verifikasi diberi verifikasi atau dihapus.

### VER-01 · Metode

**Prioritas:** Wajib · **Status:** Disetujui

Uji (diukur dengan kriteria lulus), Demonstrasi (fungsi ditunjukkan bekerja), Inspeksi (dilihat atau diukur fisik), Analisis (dibuktikan dengan perhitungan).

### VER-02 · Aturan lulus dan bukti

**Prioritas:** Wajib · **Status:** Disetujui

Tes safety (T5, T6, T8, C2, dan tes safety fase 2–3) wajib lulus semua pengulangan; tes performa minimal 4 dari 5 dengan setiap kegagalan dianalisis. Perbaikan setelah gagal mewajibkan seluruh pengulangan diulang. Log untuk semua tes; video untuk T4, T6, C3. Nama bukti: ID tes, tanggal, nomor percobaan, versi firmware.

### T1 · Fase 1 · Base

**Prioritas:** Wajib · **Status:** Disetujui

Bench (roda diangkat): arah encoder benar; kecepatan roda mengikuti 3 setpoint dengan error ≤ 5%; sensor arus dibandingkan multimeter.

### T2 · Fase 1 · Base

**Prioritas:** Wajib · **Status:** Perlu disetujui ulang

Lurus 2 m, `v_edge` (PR-02), payload maksimum (PR-12): penyimpangan ≤ 5 cm; error odometri ≤ 3%.

### T3 · Fase 1 · Base

**Prioritas:** Wajib · **Status:** Disetujui

Putar 90° ×4 berbasis gyro (setelah kalibrasi 10 putaran): error ≤ 5° per putaran.

### T4 · Fase 1 · Base

**Prioritas:** Wajib · **Status:** Perlu disetujui ulang

Akselerasi: mencapai `v_max` (PR-01); ramp 0,5 m/s² terlihat di log; payload tidak bergeser (video).

### T5 · Fase 1 · Base

**Prioritas:** Wajib · **Status:** Perlu disetujui ulang

Perintah hilang di `v_max` (PR-01): berhenti sendiri ≤ 10 cm; tidak bergerak lagi tanpa perintah baru.

### T6 · Fase 1 · Base

**Prioritas:** Wajib · **Status:** Perlu disetujui ulang

E-stop di `v_max` (PR-01): daya motor terputus, berhenti ≤ 10 cm, FAULT, butuh reset.

### T7 · Fase 1 · Base

**Prioritas:** Wajib · **Status:** Disetujui

Ketahanan 30 menit dengan payload: tanpa reset; motor, driver, buck < 60 °C; runtime ekstrapolasi ≥ 60 menit dari energi terukur.

### T8 · Fase 1 · Base

**Prioritas:** Wajib · **Status:** Disetujui

Baterai rendah (threshold dinaikkan sementara): berhenti terkontrol, kirim flag, tolak perintah gerak baru.

### C1 · Fase 1 · Comm

**Prioritas:** Wajib · **Status:** Disetujui

Rantai laptop → HP → ESP32 → STM32 selama 10 menit: p95 ≤ 100 ms, loss ≤ 1%; RSSI dicatat.

### C2 · Fase 1 · Comm

**Prioritas:** Wajib · **Status:** Disetujui

Putus per link (relay HP dimatikan, laptop diputus, link HP–ESP32 diputus): AGV berhenti; tidak bergerak lagi tanpa perintah baru.

### C3 · Fase 1 · Comm

**Prioritas:** Wajib · **Status:** Disetujui

Daya HP dari rail AGV: HP tidak reboot saat start, stop, stall, dan E-stop (video).

### C4 · Fase 1 · Comm

**Prioritas:** Wajib · **Status:** Disetujui

Selama T7: 0 disconnect dan 0 restart service relay di HP.

### C5 · Fase 1 · Comm

**Prioritas:** Sebaiknya · **Status:** Disetujui

Daya logika mati lalu hidup: rantai tersambung kembali ≤ 90 s (bentuk: OPEN-14).

### M1 · Fase 1 · Pengukuran

**Prioritas:** Wajib · **Status:** Disetujui

Profil arus per motor (start, stabil, stall singkat), dengan dan tanpa payload.

### M2 · Fase 1 · Pengukuran

**Prioritas:** Wajib · **Status:** Disetujui

Jarak meluncur saat E-stop tanpa pengereman dinamis; dasar keputusan relay pengereman.

### M3 · Fase 1 · Pengukuran

**Prioritas:** Sebaiknya · **Status:** Disetujui

Getaran chassis dari akselerometer.

### M4 · Fase 1 · Pengukuran

**Prioritas:** Wajib · **Status:** Disetujui

RSSI Wi-Fi HP di seluruh area arena.

### M5 · Fase 1 · Pengukuran

**Prioritas:** Wajib · **Status:** Disetujui

Error putar berbasis encoder sebagai pembanding T3.

### N1 · Fase 2

**Prioritas:** Wajib · **Status:** Disetujui

Line following lurus dan belok: penyimpangan dari garis (PR-10, PR-26).

### N2 · Fase 2

**Prioritas:** Wajib · **Status:** Disetujui

Berhenti di node: posisi berhenti (PR-11, FR-09, FR-47).

### N3 · Fase 2

**Prioritas:** Wajib · **Status:** Disetujui

Baca RFID setiap node; tag salah memicu berhenti (FR-33, SR-25).

### N4 · Fase 2

**Prioritas:** Wajib · **Status:** Disetujui

Zero-radius turn 90°/180°, termasuk di tengah edge; garis salah arah ditolak (FR-23, FR-60, PR-03).

### N5 · Fase 2

**Prioritas:** Wajib · **Status:** Disetujui

Benda uji standar (gelap, mengkilap, bening, tiang kecil, rendah) di berbagai posisi zona → AGV berhenti (PR-16–18, FR-41, SR-22a).

### N6 · Fase 2

**Prioritas:** Sebaiknya · **Status:** Disetujui

Halangan muncul lalu hilang sebelum waktu tunggu habis → AGV lanjut (FR-17, FR-18).

### N7 · Fase 2

**Prioritas:** Sebaiknya · **Status:** Perlu disetujui ulang

Benda menyentuh bumper samping saat AGV berputar di node → putaran berhenti, alarm `BUMPER` dengan sisi yang benar (FR-50, PR-27, SR-27).

### N8 · Fase 2

**Prioritas:** Wajib · **Status:** Perlu disetujui ulang

Akurasi load cell dan overweight (PR-23, PR-24, FR-04, SR-18). Sensor batas tray ditunda (FR-16).

### N9 · Fase 2

**Prioritas:** Wajib · **Status:** Perlu disetujui ulang

Garis hilang, AGV diangkat, bumper ditekan di setiap sisi (sisi terbaca benar) (SR-16, SR-24, SR-26, FR-34).

### N10 · Fase 2

**Prioritas:** Wajib · **Status:** Disetujui

Sensor dicabut (ToF, mux, encoder) → SAFE_STOP (SR-22, SR-23).

### N11 · Fase 2

**Prioritas:** Wajib · **Status:** Disetujui

Suhu naik dan kipas dimatikan (FR-48, FR-61, SR-21).

### N12 · Fase 2

**Prioritas:** Sebaiknya · **Status:** Disetujui

Semi-Auto: isi, tambah, kosongkan antrean; validasi edge (FR-51–57).

### N13 · Fase 2

**Prioritas:** Sebaiknya · **Status:** Disetujui

Startup: pose dari operator, pose terakhir, magnetometer, pose salah (FR-29–32, FR-49).

### S1 · Fase 3

**Prioritas:** Wajib · **Status:** Disetujui

Mission end-to-end dari MES sampai selesai, termasuk loading, unloading, dan log (FR-01–07, FR-42, FR-58, FR-59).

### S2 · Fase 3

**Prioritas:** Sebaiknya · **Status:** Disetujui

Halangan permanen → rerouting; edge berulang terblokir → batas percobaan (FR-10, FR-19, FR-25, FR-25a).

### S3 · Fase 3

**Prioritas:** Sebaiknya · **Status:** Disetujui

Operator memblokir edge, biasa dan mendesak (FR-20, FR-24, FR-26).

### S4 · Fase 3

**Prioritas:** Sebaiknya · **Status:** Disetujui

Tidak ada rute → keputusan operator, termasuk tanpa jawaban (FR-21, FR-27).

### S5 · Fase 3

**Prioritas:** Wajib · **Status:** Disetujui

Perintah supervisory dan perpindahan mode (FR-11–13, FR-40, IF-22).

### S6 · Fase 3

**Prioritas:** Sebaiknya · **Status:** Disetujui

Tiga tingkat baterai (simulasi), shutdown HP terkontrol (FR-37, FR-43, SR-19).

### S7 · Fase 3

**Prioritas:** Sebaiknya · **Status:** Disetujui

Pembatalan mission dengan dan tanpa tindakan lanjutan; antrean saat AGV tidak siap (FR-38, FR-39).

### S8 · Fase 3

**Prioritas:** Wajib · **Status:** Disetujui

Pemulihan setelah fault dan E-stop di tengah mission (FR-36, SR-03).

### S9 · Fase 3

**Prioritas:** Wajib · **Status:** Disetujui

Tampilan SCADA: posisi, state, antrean, alarm (FR-14, FR-15, FR-57, PR-21).

### S10 · Fase 3

**Prioritas:** Wajib · **Status:** Disetujui

Link HP ↔ SCADA diputus → SAFE_STOP, alarm lewat ESP32 (SR-29, IF-11).

### S11 · Fase 3

**Prioritas:** Sebaiknya · **Status:** Disetujui

Ubah parameter di tiga kelas, termasuk di luar mode Maintenance (FR-28, SR-36).

### S12 · Fase 3

**Prioritas:** Sebaiknya · **Status:** Disetujui

Versi peta tidak cocok; klien tanpa hak akses mengirim perintah (IF-15, IF-21).

### S13 · Fase 3

**Prioritas:** Wajib · **Status:** Disetujui

Ketahanan: mission berulang 60 menit di waktu terpanas (PR-14, ENV-01).

### S14 · Fase 3

**Prioritas:** Wajib · **Status:** Disetujui

Gladi demo skenario lengkap, minimal seminggu sebelum deadline.

### VER-03 · Inspeksi

**Prioritas:** Wajib · **Status:** Disetujui

Dimensi AGV (CON-03), massa (PR-13), arena (ENV-05–10, ENV-15), wiring E-stop (SR-30, SR-31), aksesibilitas (IF-30, IF-31), lampu status (IF-32), ventilasi casing.

### VER-04 · Analisis

**Prioritas:** Wajib · **Status:** Perlu disetujui ulang

Rumus zona halangan (PR-16), jarak bebas arena (ENV-08, ENV-15), hitungan drive dengan massa total PR-13 dan torsi N20, power budget, pin allocation (IF-05).

### VER-05 · Matriks keterlacakan

**Prioritas:** Wajib · **Status:** Disetujui

Satu tabel: requirement, metode, tes, status, dan link bukti. Diperbarui setiap kali ada tes.
