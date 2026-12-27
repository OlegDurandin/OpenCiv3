# AI empire simulations

Run from the repository root with the usual engine test dependencies installed.
The test skips unless an output file is specified. Use a fresh path for each
match. The test refuses to overwrite an existing report.

```sh
results=$(mktemp -d)
for seed in 123456 123457 123458; do
  for land in Archipelago Pangaea; do
    OC3_SEED="$seed" OC3_LAND="$land" OC3_EMPIRE_CSV="$results/$land-$seed.csv" \
      dotnet test EngineTests --filter FullyQualifiedName~ObserveEmpire || exit 1
  done
done
echo "$results"
```

The test generates a 60×60 map with four civilizations and roaming barbarians
using the first difficulty in the test ruleset. All four civilizations use AI
orders. The controller acts as the boundary between turns. Each game runs for
300 turns with animations off and samples every 25 turns. Defaults are Pangaea
and seed 123456. Continents is also supported.

Compare the same seeds, ruleset, map types and engine test configuration.
Keep defeated civilizations in empire totals. For averages among survivors,
report the number of surviving civilizations. A war can change the mix of
survivors and the results of every subsequent turn.

* **pop** sums city residents. **land** counts owned land tiles.
* **techs** counts known advances. **gold** is the treasury. **income**,
  **support** and **beakers** are current per-turn flows at the sample point.
* **scienceRate** and **luxuryRate** count slider steps of ten percentage
  points. **usableTrade** sums tile trade after corruption, before allocation
  and city multipliers. **corruption** and **maintenance** come from the budget.
  **specialistScience** sums the base research of assigned specialists.
* **metropolises** counts cities above the scenario's second size threshold.
  **hungry** counts cities consuming more than they produce. **atRisk** counts
  cities with more than one resident and insufficient food for the next harvest.
  These are point-in-time observations. A deficit need not cause a death.
* **continents** counts distinct landmasses with cities, including conquests.
* **roads** includes rail. **rails** counts owned land tiles with rail.
* **eligible** counts non-capital cities on the capital's continent.
  **linked** counts those reachable from the capital through a continuous
  chain of owned rail tiles and owned cities. Neutral corridors do not count. The denominator
  includes cities of civilizations that have yet to discover rail.
* **railTech** and **railInputs** indicate whether the civilization knows
  the rail technology and whether its capital has all required resources,
  respectively. **railCrews** counts unloaded units on the capital's landmass
  whose type supports laying rail. They may be busy or unable to reach a gap.
* **industrial** counts eligible cities with active production bonuses,
  at least six sustained shields after waste, no disorder and no resisters.
  **industrialLinked** counts those in the same owned rail network as the capital.
* **overseas** counts cities outside the capital's landmass, including captured
  cities. **supplied** counts those with a trade route to the capital by any
  means, including air. **harbors** counts cities with active water trade
  buildings. The samples do not distinguish newly founded cities from conquests.
