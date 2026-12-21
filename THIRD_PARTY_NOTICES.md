# Third-party notices

OpenGoTo's own code is under the MIT License (see [LICENSE](LICENSE)). It includes or uses the following works, which keep their own licenses.

## Data included in the app

### OpenNGC: `src/OpenGoTo.Core/Data/catalog.csv` (deep-sky objects)

The deep-sky rows of `catalog.csv` are derived from [OpenNGC](https://github.com/mattiaverga/OpenNGC) by Mattia Verga, licensed under [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/). They were changed from the original: fields were selected, converted and merged with the star list by `tools/build_catalog.py`. **This derived data is under CC BY-SA 4.0, not MIT.** If you redistribute it, changed or not, keep this attribution and share it under the same license.

### Yale Bright Star Catalogue: `catalog.csv` (stars)

Star rows come from the Yale Bright Star Catalogue, 5th revised edition (Hoffleit & Warren 1991), via [VizieR](https://vizier.cds.unistra.fr/) catalogue V/50. It is freely distributed by the CDS and NASA's Astronomical Data Center.

The constellation of each star without a Bayer letter or Flamsteed number was looked up in the IAU constellation boundaries of Roman (1987), *Identification of a constellation from a position* (PASP 99, 695), via VizieR catalogue VI/42. Only the resulting constellation abbreviations are included.

### Hipparcos: `catalog.csv` (star distances and colours)

The stars' distances are worked out from their parallaxes in the Hipparcos new reduction (van Leeuwen 2007, *Validation of the new Hipparcos reduction*, A&A 474, 653), via VizieR catalogue I/311, and matched to the Bright Star Catalogue through the HD numbers of the original Hipparcos catalogue (ESA 1997, *The Hipparcos and Tycho Catalogues*, ESA SP-1200), via VizieR catalogue I/239. Their B−V colours come from the Bright Star Catalogue (V/50). Both are freely distributed by the CDS.

### Distances to the Messier and Caldwell objects: `data/distances.csv`, merged into `catalog.csv`

Hand-compiled and rounded from the literature (facts, not a copied work): the globular clusters' from Harris (1996), *A Catalog of Parameters for Globular Clusters in the Milky Way* (AJ 112, 1487), 2010 edition; the Large Magellanic Cloud's from Pietrzyński et al. (2019, Nature 567, 200) and the Small's from Graczyk et al. (2020, ApJ 904, 13); the rest as commonly cited, from Cepheid, tip-of-the-red-giant-branch and redshift distances for galaxies and Gaia parallaxes for the nearer clusters and nebulae.

### Large-scale structure: `STRUCTURES` in `cosmos.js`

Hand-compiled and rounded from the literature (facts, not a copied work): the galaxy clusters' centres from the Abell catalogue (Abell, Corwin & Olowin 1989, ApJS 70, 1) and their brightest galaxies, the superclusters, great walls and voids as commonly cited, Laniakea and the Great Attractor after Tully et al. (2014, Nature 513, 71), and the far ones' distances from their redshifts in a flat ΛCDM universe with Planck 2018's parameters (Planck Collaboration 2020, A&A 641, A6).

### 2MASS Redshift Survey: `src/OpenGoTo.Server/Pages/data/galaxies.bin`

The galaxies of the cosmic web are the 2MASS Redshift Survey (Huchra et al. 2012, *The 2MASS Redshift Survey—Description and Data Release*, ApJS 199, 26), via VizieR catalogue J/ApJS/199/26 (doi:10.26093/cds/vizier.21990026), freely distributed by the CDS. `tools/build_galaxies.py` keeps each galaxy's position, Ks magnitude and a distance worked out from its redshift. This publication makes use of data products from the Two Micron All Sky Survey, which is a joint project of the University of Massachusetts and the Infrared Processing and Analysis Center/California Institute of Technology, funded by the National Aeronautics and Space Administration and the National Science Foundation. This research has made use of the VizieR catalogue access tool, CDS, Strasbourg, France.

### Natural Earth: `src/OpenGoTo.Core/Data/coastlines.txt`

The coastlines of the globe are made with [Natural Earth](https://www.naturalearthdata.com) (1:110m coastlines), free vector and raster map data in the public domain, simplified to 0.1° by `tools/build_coastlines.py`.

### Abell planetary nebulae and Sharpless HII regions: `catalog.csv`

The Abell planetary nebulae (positions, names, cross-identifications and optical diameters) come from the Strasbourg-ESO Catalogue of Galactic Planetary Nebulae (Acker, Ochsenbein, Stenholm, Tylenda, Marcout & Schohn 1992), via VizieR catalogue V/84. The Sharpless HII regions (positions and diameters) come from Sharpless (1959), *A Catalogue of H II Regions* (ApJS 4, 257), via VizieR catalogue VII/20. Both are freely distributed by the CDS.

### World Atlas of Artificial Night Sky Brightness: `src/OpenGoTo.Core/Data/skyglow.bin`

How much artificial light brightens the sky at each place comes from the World Atlas of Artificial Night Sky Brightness, licensed under [CC BY-NC 4.0](https://creativecommons.org/licenses/by-nc/4.0/). It was changed from the original: `tools/build_skyglow.py` averaged the 30-arcsecond map into 2-arcminute cells, kept the original 30-arcsecond cells only in and around towns and cities (where the sky changes faster than 2-arcminute cells show), and stored each cell to about 0.05 magnitudes. **This derived data is under CC BY-NC 4.0, not MIT: it may not be used for commercial purposes.** To use OpenGoTo commercially, remove the file (the app then assumes a suburban sky unless one is set by hand) or get permission from the atlas's authors. Its citations, which the licence asks be kept:

1. Falchi, F.; Cinzano, P.; Duriscoe, D.; Kyba, C. C. M.; Elvidge, C. D.; Baugh, K.; Portnov, B.; Rybnikova, N. A.; Furgoni, R. (2016): Supplement to: The New World Atlas of Artificial Night Sky Brightness. GFZ Data Services. https://doi.org/10.5880/GFZ.1.4.2016.001
2. Falchi F, Cinzano P, Duriscoe D, Kyba CC, Elvidge CD, Baugh K, Portnov BA, Rybnikova NA, Furgoni R. The new world atlas of artificial night sky brightness. Science Advances. 2016;2(6):e1600377. https://doi.org/10.1126/sciadv.1600377

### Yale Bright Star Catalogue: `src/OpenGoTo.Core/Data/starfield.txt`

The stars of the sky darkness test's charts (all of the catalogue down to magnitude 6.5), made by `tools/build_starfield.py`, from the same catalogue and source as the star rows above.

### Solar System Scope: `src/OpenGoTo.Server/Pages/textures` (maps of the Sun, Moon and planets)

The maps wrapped round the Sun, the Moon, the planets and Saturn's rings are from [Solar System Scope](https://www.solarsystemscope.com/textures/) by INOVE, licensed under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). They were changed from the original: `tools/build_textures.py` scaled some down, re-encoded them and averaged the rings' strip into one row. The changed maps are under CC BY 4.0 too; keep this attribution if you redistribute them.

### d3-celestial: `src/OpenGoTo.Core/Data/constellations.txt`

Constellation figures and names are converted from [d3-celestial](https://github.com/ofrohn/d3-celestial) by `tools/build_constellations.py`.

```
Copyright (c) 2015, Olaf Frohn
All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

* Redistributions of source code must retain the above copyright notice, this
  list of conditions and the following disclaimer.

* Redistributions in binary form must reproduce the above copyright notice,
  this list of conditions and the following disclaimer in the documentation
  and/or other materials provided with the distribution.

* Neither the name of the copyright holder nor the names of its
  contributors may be used to endorse or promote products derived from
  this software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## Data downloaded while the app runs

These are fetched from their services when the feature is on; none is bundled.

| Data | Source | Terms |
|---|---|---|
| Map tiles | [OpenStreetMap](https://www.openstreetmap.org/copyright) | © OpenStreetMap contributors, ODbL. Tile use follows the [OSM tile usage policy](https://operations.osmfoundation.org/policies/tiles/). |
| Weather forecast | [Open-Meteo](https://open-meteo.com) | CC BY 4.0, free for non-commercial use |
| The world's cloud cover (the Earth seen from space) | [NOAA GFS](https://www.nco.ncep.noaa.gov/pmb/products/gfs/) via [NOMADS](https://nomads.ncep.noaa.gov) | US government work, public domain |
| Satellite orbits | [CelesTrak](https://celestrak.org) | Public orbital data |
| Satellite brightness and sizes | [Mike McCants' qs.mag](https://www.mmccants.org/) | Public amateur data |
| Aircraft positions | [adsb.lol](https://adsb.lol) | ODbL |
| Aircraft models and routes | [adsbdb.com](https://www.adsbdb.com) | Free public API |
| Info cards: article text and pictures | [Wikipedia](https://en.wikipedia.org) and [Wikimedia Commons](https://commons.wikimedia.org) | Text CC BY-SA 4.0; pictures under their own licences (each links to its file page). Shown, not stored. |
| Info cards: stars and deep-sky objects | [SIMBAD](https://simbad.cds.unistra.fr), via the CDS Sesame resolver | "This research has made use of the SIMBAD database, CDS, Strasbourg Astronomical Observatory, France." |
| Info cards: satellites | [Wikidata](https://www.wikidata.org) and [SatNOGS DB](https://db.satnogs.org) | Wikidata CC0; SatNOGS DB CC BY-SA 4.0 |
| Info cards: aircraft photos | [Planespotters.net](https://www.planespotters.net) public photo API | © each photographer; shown with their name and a link to the photo, as the API's terms ask |

## Libraries (NuGet)

All MIT-licensed: [ASCOM.Alpaca.Components and ASCOM.Com.Components](https://github.com/ASCOMInitiative/ASCOMLibrary), [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet), [QRCoder](https://github.com/codebude/QRCoder), System.IO.Ports and Microsoft.Extensions.Hosting (the [.NET runtime](https://github.com/dotnet/runtime)). Tests use xUnit (Apache 2.0) and coverlet (MIT).

## Methods and references

Sun, Moon and planet positions follow Paul Schlyter's *How to compute planetary positions*. Moonlight in the sky follows Krisciunas & Schaefer, *A model of the brightness of moonlight* (PASP 103, 1991); the faintest star the eye sees under a sky of a given brightness, the usual fit to Schaefer's model of the eye; the star-count test, the method of the [Globe at Night](https://globeatnight.org) project. SGP4 follows Vallado, Crawford, Hujsak & Kelso, *Revisiting Spacetrack Report #3* (2006). The AUX command codes, position format and rate units are taken from the INDI `celestronaux` driver's documentation of the protocol. Astronomy routines are checked against Jean Meeus, *Astronomical Algorithms*.

## Trademarks

Celestron, NexStar, SkyPortal and StarSense are trademarks of Celestron, LLC. Meade, Sky-Watcher, iOptron and other names belong to their owners. This project is not affiliated with, endorsed by or supported by any of them.
