import argparse
import gzip
import math
import re
import unicodedata
import zipfile
from collections import defaultdict
from dataclasses import dataclass, field
from pathlib import Path

KM_PER_DEGREE = 111.195
SMALLEST_TOWN = 5000
SEATS = {"PPLC", "PPLA", "PPLA2"}
DISTRICTS = {"PPLX"}
GONE = {"PPLQ", "PPLH", "PPLW", "PPLCH"}
WIDEST_CITY_KM = 40
KM_PER_ROOT_PERSON = 0.01
CITY_TO_DISTRICT_RATIO = 3
RESERVED = re.compile(r"(con|prn|aux|nul|com\d|lpt\d)", re.IGNORECASE)


@dataclass(eq=False)
class Town:
    name: str
    latitude: float
    longitude: float
    code: str
    region: str
    population: int
    parent: "Town | None" = field(default=None, repr=False)

    @property
    def reach_km(self) -> float:
        return min(WIDEST_CITY_KM, KM_PER_ROOT_PERSON * math.sqrt(self.population))

    @property
    def city(self) -> "Town":
        return self.parent.city if self.parent else self

    def distance_km(self, other: "Town") -> float:
        latitude = (self.latitude - other.latitude) * KM_PER_DEGREE
        across = (self.longitude - other.longitude + 180) % 360 - 180
        return math.hypot(latitude, across * KM_PER_DEGREE * math.cos(math.radians(self.latitude)))

    def takes_in(self, other: "Town") -> bool:
        enough = other.population if other.code in DISTRICTS else other.population * CITY_TO_DISTRICT_RATIO
        return self.code not in DISTRICTS and self.population > enough and self.distance_km(other) <= self.reach_km


def read_towns(archive: Path) -> list[Town]:
    towns = []
    with zipfile.ZipFile(archive) as files:
        for line in files.read("cities1000.txt").decode("utf-8").splitlines():
            c = line.split("\t")
            population = int(c[14] or 0)
            if c[7] in GONE or "DUPLICATE OF" in c[1] or population < SMALLEST_TOWN and c[7] not in SEATS:
                continue
            towns.append(Town(unicodedata.normalize("NFC", c[1]).split("/")[0].strip(), float(c[4]), float(c[5]), c[7], f"{c[8]}.{c[10]}", population))
    return towns


def join_districts(towns: list[Town]) -> None:
    by_region = defaultdict(list)
    for town in towns:
        by_region[town.region].append(town)
    for region in by_region.values():
        region.sort(key=lambda t: -t.population)
        for i, town in enumerate(region):
            town.parent = next((bigger for bigger in region[:i] if bigger.takes_in(town)), None)


def name_folders(towns: list[Town], regions: dict[str, str]) -> dict[Town, str]:
    folders, taken = {}, set()
    for city in sorted({t.city for t in towns}, key=lambda t: (-t.population, t.region, t.name, t.latitude)):
        repeated = city.name.casefold() in taken
        taken.add(city.name.casefold())
        folders[city] = f"{city.name}, {regions.get(city.region, city.region[:2])}" if repeated or RESERVED.fullmatch(city.name) else city.name
    return folders


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("cities", type=Path)
    parser.add_argument("regions", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()

    regions = {code: unicodedata.normalize("NFC", name).replace("/", "-") for code, name, *_ in (line.split("\t") for line in args.regions.read_text("utf-8").splitlines())}
    towns = read_towns(args.cities)
    join_districts(towns)
    folders = name_folders(towns, regions)
    names = sorted(set(folders.values()))
    index = {name: i for i, name in enumerate(names)}
    lines = sorted(f"{t.latitude:.3f} {t.longitude:.3f} {index[folders[t.city]]}" for t in towns)
    text = "\n".join([*names, "", *lines, ""])
    args.output.write_bytes(gzip.compress(text.encode("utf-8"), 9, mtime=0))
    print(f"{len(towns)} towns, {len(names)} cities, {args.output.stat().st_size / 1024:.0f} KB")


if __name__ == "__main__":
    main()
