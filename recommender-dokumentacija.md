# DriveOps — Recommender sistem (dokumentacija)

> Dokument opisuje stvarnu implementaciju preporuke vozača u DriveOps backendu.
> Kod: `DriveOpsAPI/DriveOps.Application/Services/DriverRecommendationService.cs`,
> `DriveOpsAPI/DriveOps.Application/DTOs/RecommendationDtos.cs`, `DriveOpsAPI/DriveOps.API/Controllers/TripController.cs`.

## 1. Svrha

Recommender podržava **dispatchera/admina** u management aplikaciji pri dodjeli vozača na
zahtjev za vožnju (`POST /api/trip/{id}/assign`). Za odabranu vožnju u statusu
`Requested` ili `NoDriverAvailable` vraća rangiranu listu kandidata
(`GET /api/trip/{id}/recommended-drivers?count=5`), tako da dispečer ne mora ručno
pretraživati sve vozače. Preporuka je **objašnjiva**: svaki kandidat nosi komponente
skora (blizina, rejting, istorija vožnji, dostupnost i preferencija dispečera), a
management UI ih prikazuje kao liniju „Why: …“. Kandidati iz rezervnog (fallback)
pretraživanja su jasno označeni (`isFallback`), pa se ne miješaju sa primarnom listom.

## 2. Ulazni podaci

Svi signali se čitaju iz MySQL baze (`200081_api`), iz tabele `Drivers`:

| Signal | Kolona | Gdje se upisuje u aplikaciji |
|---|---|---|
| Trenutna GPS lokacija | `CurrentLatitude`, `CurrentLongitude`, `LastLocationUpdate` | `PATCH /api/driver/{id}/location` (`DriverService.UpdateDriverLocationAsync`) i Realtime GPS tok: `LocationHub.SendDriverLocation` → `driver.location.received` → `DriverLocationReceivedConsumer` (API) perzistira lokaciju. Mobilna aplikacija šalje GPS dok je vožnja aktivna (geolocator, filter 25 m). |
| Online status | `IsOnline` | `PATCH /api/driver/{id}/status` (`DriverService.SetDriverOnlineStatusAsync`) — vozač uključuje/isključuje dostupnost u mobilnoj aplikaciji; objavljuje `driver.availability`. |
| Životni status | `Status` | `POST /api/driver/{id}/activate`, `/suspend`, onboarding/promote (novi vozači su `Pending` dok ih dispečer ne odobri). |
| Rejting | `Rating` | Perzistirana kolona profila vozača. Na svaki `POST /api/trip/{id}/rate` sa `isCustomerRating=true`, `TripService.RateTripAsync` rekalkuliše prosjek iz `Trips.CustomerRating` svih završenih vožnji vozača; trenutna vožnja se isključuje iz upita pa izmjena ocjene ne broji istu ocjenu dvaput. `Trips.DriverRating` (ocjena kupca od strane vozača) ostaje samo na vožnji i ne mijenja `Customer.Rating`. |
| Broj vožnji | `TotalTrips` | Inkrementira se u `TripService.CompleteTripAsync` pri završetku vožnje. |
| Svježina GPS lokacije | `LastLocationUpdate` | Ažurira se uz `CurrentLatitude/Longitude` pri svakom prijemu lokacije; koristi se kao signal dostupnosti/radnog vremena. |

Napomena: lokacija je jedini signal koji se mijenja u realnom vremenu tokom rada
aplikacije; rejting i `TotalTrips` su perzistirane vrijednosti profila. Zato se
preporuke računaju **na zahtjev** (nema keširanja), nad svježim podacima iz baze.
Preferencija dispečera je za sada neutralan placeholder (0.5) jer u modelu ne postoji
perzistirana preferencija; istorija se izvodi iz `TotalTrips`, a radno vrijeme iz
svježine GPS lokacije.

## 3. Hard filteri

Prije bodovanja kandidati moraju zadovoljiti sve uslove:

1. **Stanje vožnje** — preporuke se vraćaju samo za vožnje u statusu `Requested`
   ili `NoDriverAvailable`; u suprotnom servis baca `InvalidOperationException`
   (kontroler → 400).
2. **Dostupnost** — `IDriverRepository.GetNearbyDriversAsync` vraća samo vozače sa
   `IsOnline == true` i `Status == Active`, koji imaju GPS koordinate. Vozači na
   vožnji (`OnTrip`) su po konstrukciji isključeni.
3. **Primarni radijus 10 km** — u osnovnu listu ulaze samo kandidati čija je
   **stvarna** Haversine udaljenost od pickup tačke ≤ 10 km
   (`PrimaryRadiusKm = 10`, `GeoHelper.DistanceKm`). Bounding box iz repozitorija je
   samo SQL prefiltar i nikada sam ne odlučuje da li je kandidat unutar radijusa.
4. **Fallback 10–20 km** — ako primarna lista ima manje od traženog `count`,
   dopunjuje se kandidatima čija je stvarna udaljenost > 10 km i ≤ 20 km
   (`FallbackRadiusKm = 20`). Takvi kandidati nose `isFallback = true` i nikada se ne
   prikazuju kao primarni. Kandidati dalji od 20 km se ne vraćaju.
5. **Vozilo za dodjelu** — svaki kandidat se obogaćuje prvim vozilom u statusu
   `Available` (`VehicleId`, `VehiclePlate`). Bez vozila dugme za dodjelu je
   onemogućeno u UI-ju.

## 4. Formula bodovanja

Za svakog kandidata:

```
distanceScore         = max(0, 1 − distanceKm / tierRadiusKm)   // tierRadiusKm = 10 (primary) ili 20 (fallback)
ratingScore           = (rating ?? 5.0) / 5                     // 0–1
historicalScore       = TotalTrips / max(TotalTrips kandidata)  // 0.5 ako nema podataka
workingHoursScore     = svježina LastLocationUpdate             // ≤15 min = 1.0; ≤60 min = 0.5; starije = 0.0; null = 0.5
dispatcherScore       = 0.5                                      // neutralan placeholder
score = 0.35 · distanceScore
      + 0.20 · ratingScore
      + 0.25 · historicalScore
      + 0.15 · workingHoursScore
      + 0.05 · dispatcherScore
```

Primarni kandidati se sortiraju opadajuće po `score` i vraća se top `count`
(1–20, default 5). Ako ih je manje od `count`, fallback kandidati se sortiraju
odvojeno i dodaju na kraj do popune `count`.

**Zašto ove težine?**

- **Blizina (0.35)** ostaje najjači pojedinačni signal jer direktno određuje ETA.
- **Rejting (0.20)** nagrađuje kvalitet usluge i razbija izjednačenja.
- **Istorija (0.25)** daje prednost iskusnijim vozačima kroz `TotalTrips`.
- **Dostupnost / radno vrijeme (0.15)** nagrađuje vozače sa svježim GPS signalom,
  odnosno vozače koji su aktivni u ovom trenutku.
- **Preferencija dispečera (0.05)** je zadržana u formuli kao mjesto za budući
  perzistirani signal; trenutno je neutralna i ne mijenja rang.
- Zbir težina je 1.0, pa je `score` uvijek u intervalu 0–1 i direktno se prikazuje
  kao progress bar u management UI-ju.

## 5. Primjer iz Mostar demo seed-a

Seed (`SeedData.SeedAsync`) ima tačno dva rezervabilna vozača:

| Vozač | Udaljenost od pickup-a | Rejting | distanceScore | ratingScore | historicalScore | hoursScore | dispatcherScore | score |
|---|---|---|---|---|---|---|---|---|
| Marcus Johnson | ~0.5 km | 4.90 | **0.95** | **0.98** | 342/342 = **1.00** | **1.00** | **0.50** | **~0.95** |
| Sarah Williams | ~8.0 km | 4.85 | **0.20** | **0.97** | 290/342 = **0.85** | **1.00** | **0.50** | **~0.65** |

Marcus je rangiran prvi (~0.95 > ~0.65): blizina i istorija prevladavaju, iako
Sarah ima praktično isti rejting. David (offline), Emily (`Inactive`) i James
(`Suspended`) ne prolaze tvrdi filter dostupnosti. Oba seed vozača imaju svjež
`LastLocationUpdate` (hoursScore = 1.0), a Sarah bi ušla u fallback listu samo da
je udaljena više od 10 km.

## 6. Objašnjive preporuke (explainability)

`RecommendedDriverDto` (API) i `RecommendedDriver` (Flutter model) nose komponente
skora pored konačnog `score`:

```json
{
  "driverId": "...",
  "driverName": "Marcus Johnson",
  "rating": 4.90,
  "distanceKm": 0.5,
  "distanceScore": 0.95,
  "ratingScore": 0.98,
  "historicalScore": 1.00,
  "workingHoursScore": 1.00,
  "dispatcherPreferenceScore": 0.50,
  "isFallback": false,
  "score": 0.95
}
```

Management UI (`recommended_drivers_section.dart`, kartica vozača) prikazuje:

```
Why: 95% proximity (0.5 km) · 98% rating (4.9★) · 100% history ·
     100% availability · 50% dispatcher → score 0.95
```

Kada je kandidat iz rezervnog pretraživanja, kartica dodatno prikazuje oznaku
`fallback` (`isFallback = true`), pa dispečer zna da je vozač izvan primarnih 10 km.

Time korisnik (dispečer) vidi **zašto** je neki vozač preporučen, a ne samo
rangirani redni broj. `distanceScore` je `null` kada vozač nema GPS fix, pa UI
prikazuje „no GPS“.

## 7. Ograničenja i budući signali

- **Rejting se rekalkuliše na `RateTrip`** — `Drivers.Rating` se ažurira iz
  `Trips.CustomerRating` završenih vožnji. Postojeće profilne vrijednosti (npr. seed)
  ostaju nepromijenjene dok se vozač ne ocijeni prvi put; nema startup backfilla.
  Izmjena ocjene je dozvoljena i sigurna jer se trenutna vožnja isključuje iz upita
  prije dodavanja nove vrijednosti.
- **Nije prava matrična Collaborative Filtering** — istorijski signal je volumen
  vožnji (`TotalTrips`), ne user-item matrica sličnosti. Prava CF bi zahtijevala
  poseban upit/servis nad istorijom kupac–vozač.
- **Radno vrijeme je aproksimacija** — koristi se svježina `LastLocationUpdate`
  (≤15 min = 1.0, ≤60 min = 0.5, starije = 0.0, null = 0.5), ne perzistirani raspored
  smjena.
- **Preferencija dispečera je placeholder** — u modelu ne postoji perzistirana
  preferencija, pa je komponenta fiksno 0.5 i ne utiče na rang. Buduće proširenje je
  tabela/kolona sa preferiranim vozačima po dispečeru.
- **Nema istorije prihvatanja** — stopa prihvatanja/odbijanja (`trip.declined`) i
  prosječno vrijeme do dolaska nisu uključeni u skor.
- **Nema predikcije saobraćaja** — udaljenost je Haversine (prava linija), ne OSRM
  vrijeme vožnje; OSRM se koristi za estimate fare/distance, ali ne u samom skoru.
- **Fallback je ograničen na 20 km** — kandidati 10–20 km se vraćaju samo kao
  dopuna primarne liste i uvijek nose `isFallback = true`; kandidati dalji od 20 km
  se ne vraćaju.

## 8. Glavna logika (tok izvršavanja)

Implementacija je u `DriverRecommendationService.GetRecommendedDriversAsync`
(`DriveOpsAPI/DriveOps.Application/Services/DriverRecommendationService.cs`), a
poziva se iz `TripController.GetRecommendedDrivers` na ruti
`GET /api/trip/{id}/recommended-drivers?count=5` (samo role `admin` i `dispatcher`).

### 8.1 Koraci algoritma

1. **Učitaj vožnju**
2. **Provjeri stanje**
3. **Učitaj kandidate** — `GetNearbyDriversAsync` se poziva sa
   `FallbackRadiusKm = 20` i `pageSize = 200`; vraća samo `IsOnline == true`,
   `Status == Active`, sa postavljenim koordinatama, unutar 20 km bounding boxa.
4. **Tačna udaljenost** — za svakog kandidata računa se Haversine
   (`GeoHelper.DistanceKm`); kandidati sa stvarnom udaljenošću > 20 km se odbacuju.
5. **Podjela na nivoe** — `primary` = stvarna udaljenost ≤ 10 km,
   `fallback` = 10 km < udaljenost ≤ 20 km.
6. **Istorijski maksimum** — `maxTotalTrips` se računa preko svih kandidata.
7. **Bodovanje** — za svakog kandidata:
   - `distanceScore = max(0, 1 − distanceKm / tierRadiusKm)` gdje je `tierRadiusKm`
     10 za primary odnosno 20 za fallback;
   - `ratingScore = (Rating ?? 5.0) / 5.0`;
   - `historicalScore = TotalTrips / maxTotalTrips` (0.5 ako nema podataka);
   - `workingHoursScore` iz svježine `LastLocationUpdate`;
   - `dispatcherPreferenceScore = 0.5`;
   - `score = 0.35·distance + 0.20·rating + 0.25·history + 0.15·hours + 0.05·dispatcher`.
8. **Rangiranje po nivoima** — primary se sortira opadajuće i uzima `count`.
   Ako je primary kraći od `count`, fallback se sortira odvojeno i dodaje na kraj
   do popune `count`. Fallback nikada ne ulazi u primarnu listu.
9. **Obogati vozilom** — za svakog vraćenog kandidata bira se njegovo dostupno
   vozilo ili neraspoređeno rezervno vozilo; ako ga nema, `VehicleId`/`VehiclePlate`
   ostaju `null`.
10. **Vrati DTO listu** — `RecommendedDriverDto` nosi `DistanceKm`, `DistanceScore`,
    `RatingScore`, `HistoricalScore`, `WorkingHoursScore`,
    `DispatcherPreferenceScore`, `IsFallback`, `Score`, `VehicleId` i `VehiclePlate`
    (vidi sekciju 6).

### 8.2 Pseudokod

```text
GetRecommendedDriversAsync(tripId, count):
    trip = tripRepo.GetByIdAsync(tripId) or throw NotFound

    if trip.TripStatus not in {Requested, NoDriverAvailable}:
        throw InvalidOperation("Trip is not in an assignable state.")

    candidates = driverRepo.GetNearbyDriversAsync(
        trip.PickupLatitude, trip.PickupLongitude, radiusKm = 20, pageSize = 200)

    measured = []
    for driver in candidates where driver has coordinates:
        distanceKm = Haversine(driver.location, trip.pickup)
        if distanceKm <= 20:
            measured.add((driver, distanceKm))

    maxTotalTrips = max(driver.TotalTrips ?? 0 for (driver, _) in measured)

    scored = []
    for (driver, distanceKm) in measured:
        isFallback = distanceKm > 10
        tierRadiusKm = isFallback ? 20 : 10

        distanceScore = max(0, 1 - distanceKm / tierRadiusKm)
        ratingScore = (driver.Rating ?? 5.0) / 5.0
        historicalScore = maxTotalTrips > 0
            ? (driver.TotalTrips ?? 0) / maxTotalTrips
            : 0.5
        workingHoursScore = freshLastLocationUpdate
            ? 1.0 / 0.5 / 0.0
            : 0.5
        dispatcherScore = 0.5

        score = 0.35 * distanceScore
              + 0.20 * ratingScore
              + 0.25 * historicalScore
              + 0.15 * workingHoursScore
              + 0.05 * dispatcherScore

        scored.add(RecommendedDriverDto(...))

    primary = scored.Where(not isFallback).OrderByDescending(Score).Take(count)
    if primary.Count < count:
        primary.add(scored.Where(isFallback)
                           .OrderByDescending(Score)
                           .Take(count - primary.Count))

    for dto in primary:
        vehicle = assigned available vehicle or unassigned spare
        if vehicle != null:
            dto.VehicleId = vehicle.Id
            dto.VehiclePlate = vehicle.LicensePlate

    return primary
```

### 8.3 Napomene o implementaciji

- **Nema keširanja** — svaki poziv ponovo čita bazu, pa je preporuka uvijek nad
  svježim lokacijama i statusima.
- **Dva nivoa filtriranja udaljenosti** — bounding box u repozitoriju je samo
  jeftin prefiltar; konačna udaljenost i `distanceScore` uvijek se računaju tačno
  Haversine formulom u servisu.
- **Maksimalno 200 kandidata po upitu** — `GetNearbyDriversAsync` se poziva sa
  `pageSize = 200`; u rijetkim slučajevima sa više dostupnih vozača, ostatak se ne
  razmatra.
- **N+1 upit za vozila** — vozilo se traži u petlji za svakog vraćenog kandidata;
  prihvatanje ovog troška je namjerno jer je `count` mali (default 5), a
  pojednostavljuje obogaćivanje vozilom.
- **Fallback je odvojen** — kandidati 10–20 km nikada se ne miješaju sa primarnom
  listom; dodaju se samo kao dopuna i uvijek nose `isFallback = true`.
