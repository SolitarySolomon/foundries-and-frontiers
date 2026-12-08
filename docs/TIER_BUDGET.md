# What a building costs at each tier, and why

The blueprints were drawn for their look first. Priced, they asked for things no village at
their tier could earn: 900 clay for the emberkin headman's hut, 481 wood for one norse hovel,
69 wood for a tier 0 shelter that a village with nothing but a forager has to gather in
sticks at a quarter of a wood each. This file is the budget they were brought back inside,
and the reasoning, so the next blueprint can be checked against it.

## What a village can earn, by tier

Read from the code, not measured in game. Which job brings in which pool:

| Pool | Tier 0 | Tier 1 adds |
|---|---|---|
| Wood | Forager: loose sticks, 0.25 each | Lumberjack: whole trees, with an axe |
| Stone | Forager: loose stones 0.5, boulders 2.5 | nothing (quarrier and miner are tier 3) |
| Earth | Builder: spoil from levelling a sloped plot or site | nothing |
| Clay | **nothing** | **nothing** |
| Food, cloth | Forager | Farmer, herder, angler, cook |

A village is founded with an empty ledger apart from its seed kit. Tiers change only through
`VillageRegistry.SetTier`: the `/ff village tier` command, and from 0.26.0 the tier gates
(`VillageRegistry.Tiers.cs`).

Two gaps follow from that table, and both are economy problems rather than blueprint ones:

- **Clay has no income at any tier.** No AI task works a clay pit. Any blueprint with clay in
  it waits for a player to deposit clay. So no tier 0 or tier 1 building uses any.
- **Earth only comes from slopes.** The builder earns it by cutting spoil when it levels a
  sloped plot or site. A village on flat ground earns none, and every bed in the game costs
  earth: a hay bed is 12 (three hay bales, four dry grass each) and a wooden one 15.5. So
  **a village on flat ground can never house anyone, at any tier, whatever the blueprints
  say.** That was true at 0.18.0 too. It needs an earth income (a forager that cuts dry
  grass with a knife is the obvious one, since tall grass drops nothing without one), and
  it is listed as the first follow-up in the merge notes.

How much of each a village earns in a day is **not known**. The timers are in the code
(a work day is 7:00 to 19:00, 2.2 seconds a block before tool speed, a forager at 0.6 of
that), but the walking between targets dominates and only a game can measure it. The bands
below are design targets: proportions between tiers, not promises about days.

## The bands

| Tier | Building | Band (all pools added) | Rule |
|---|---|---|---|
| 0 | Shelter | 25 to 40 | Wood from sticks only, so 10 wood or less where the look allows. Earth for the bed. |
| 0 | Campfire, camp larder | 20 or less | |
| 1 | Hovel | 100 to 200 | No clay. Stone 30 or less, except the one stone house that is the point of its variant. Wood is the tier's real income. |
| 1 | Commons firepit | 80 to 150 | |
| 1 | Headman's hut | about 1.5 to 2 hovels, 400 at most | The larger goal of the tier. |

A pool unit is roughly one ordinary thing (a log is 4, a plank 0.25, a loose stone 0.5, a
soil block 1), so adding pools together is a fair first measure of effort.

## What changed

Materials only. No footprint, height or layout changed except where noted.

- **Clay out everywhere.** Mud brick (emberkin) became rammed earth, which is the same
  adobe look at 0.5 earth a block instead of 3.4 clay. Daub (norman) and green wattle
  (woodfolk) became plain cob. The red clay roof on the stone footed norman house became
  thatch.
- **Hay bale walls** (woodfolk) became cob. A bale is 4 earth; cob is 0.45.
- **Woodfolk roofs** and the norse byre house went from thatch (2 earth a slope block) to
  sod (0.875), the look both cultures already use elsewhere.
- **`cob-normal` became `cob-none`.** The grassy variant has no recipe and fell through to
  the material price; plain cob is priced by its own recipe.
- **Logs where planks will do.** The stave hall (hovel-norse-b) is plank staves now, with
  log posts only at the porch; its interior posts and benches are planks too. Norse hall
  benches, the woodfolk commons seats, and the middle posts of the norman timber frames
  went the same way. Corner and door posts stay logs.
- **Tier 0.** The norman and woodfolk shelters stand on fence posts instead of logs, with a
  plank ridge. The campfire is four boulders and four loose stones (decoration) instead of
  eight boulders. The camp larder is plain cob.
- **The norman commons firepit** has a cob half wall instead of drystone, and the stone
  footed norman house keeps one course of cobble instead of two.

## Before and after

All in the pools the in-game crate charges, priced by `tools/BlueprintForge` (`check`).
**`/ff buildings` in game is the authoritative figure.** The 0.18.0 column is 0.18.0's
assets priced the way 0.18.0 charged (each block's typed weight), with this pass's pricer
fixes for recipes and turned ridges, so the two columns differ only by what changed.

| Building | Tier | 0.18.0 | Now | Now, total |
|---|---|---|---|---|
| campfire | 0 | 2 wood, 8 stone | 2 wood, 12 stone | 14 |
| camplarder | 0 | 4 wood, 21 earth | 4 wood, 9.4 earth | 13.4 |
| shelter-emberkin | 0 | 13 wood, 23 earth | 13 wood, 23 earth | 36 |
| shelter-norman | 0 | 37 wood, 26 earth | 10 wood, 18.3 earth | 28.3 |
| shelter-norse | 0 | 1 wood, 28 earth | 1 wood, 28 earth | 29 |
| shelter-woodfolk | 0 | 69 wood, 1 clay, 12 earth | 18 wood, 13.8 earth | 31.8 |
| commonsfirepit-emberkin | 1 | 18 wood, 270 clay, 28 earth | 18 wood, 68 earth | 86 |
| commonsfirepit-norman | 1 | 34 wood, 19 stone, 102 earth | 34 wood, 110.6 earth | 144.6 |
| commonsfirepit-norse | 1 | 55 wood, 72 earth | 55 wood, 72 earth | 127 |
| commonsfirepit-woodfolk | 1 | 98 wood, 206 earth | 62 wood, 88.3 earth | 150.3 |
| hovel-emberkin-a | 1 | 25.5 wood, 276.8 clay, 35.5 earth | 25.5 wood, 76.5 earth | 102 |
| hovel-emberkin-b | 1 | 9 wood, 691.9 clay, 15.5 earth | 9 wood, 118 earth | 127 |
| hovel-emberkin-c | 1 | 3.5 wood, 594 clay, 15.5 earth | 3.5 wood, 103.5 earth | 107 |
| hovel-norman-a | 1 | 91.5 wood, 10 clay, 120.5 earth | 59.5 wood, 142.1 earth | 201.6 |
| hovel-norman-b | 1 | 75.5 wood, 15 clay, 148.5 earth | 35.5 wood, 180 earth | 215.5 |
| hovel-norman-c | 1 | 21 wood, 42 stone, 36.8 clay, 15.5 earth | 21 wood, 52.5 stone, 122 earth | 195.5 |
| hovel-norse-a | 1 | 117.5 wood, 164.5 earth | 81.5 wood, 120.5 earth | 202 |
| hovel-norse-b | 1 | 481 wood, 15.5 earth | 175 wood, 15.5 earth | 190.5 |
| hovel-norse-c | 1 | 72 wood, 267.5 earth | 72 wood, 124.3 earth | 196.3 |
| hovel-woodfolk-a | 1 | 75 wood, 11.3 clay, 235.5 earth | 75 wood, 96 earth | 171 |
| hovel-woodfolk-b | 1 | 3.5 wood, 15.5 clay, 192.5 earth | 3.5 wood, 105.5 earth | 109 |
| hovel-woodfolk-c | 1 | 31.5 wood, 15.3 clay, 191.5 earth | 31.5 wood, 113 earth | 144.5 |
| headmanshut-emberkin | 1 | 11.8 wood, 901.1 clay, 15.5 earth | 11.8 wood, 149 earth | 160.8 |
| headmanshut-norman | 1 | 101.5 wood, 18.5 clay, 221.5 earth | 101.5 wood, 254.8 earth | 356.3 |
| headmanshut-norse | 1 | 139 wood, 253.1 earth | 139 wood, 188.2 earth | 327.2 |
| headmanshut-woodfolk | 1 | 161 wood, 23 clay, 415.5 earth | 161 wood, 193.7 earth | 354.7 |

Some rows went up, and that is the pricing, not the blueprint. Stone is now worth what the
game's drops say (a loose stone 0.5, a boulder 2.5, cobble 2.5), and a building pays what
the crate would charge for each block, which for thatch is its recipe of two thatch.

Still outside a band, on purpose or for want of a better block:

- **The norman hovels sit at the top of the band** (196 to 216), because a thatch roof is 2
  earth a slope block and thatch is the norman look. Sod would halve it.
- **hovel-norman-c carries 52.5 stone** (one course of cobble), above the tier 1 stone line,
  because a stone footing is what that variant is. A village short of stone has two other
  norman hovels to choose from.
- **The emberkin headman's hut is cheap for a headman's hut** (161, against hovels of 102 to
  127). Rammed earth is simply a cheap wall.

## Checking it in game

1. `/ff buildings` lists every building with its in-game cost. Compare with the table.
2. Found a village on a slope and one on flat ground, leave each a few in-game days at tier
   0, then `/ff village ledger` for the daily flow by pool. The flat one should show no earth
   coming in, which is the gap above.
3. `/ff village tier 1` and a few more days. Wood should jump once the lumberjack has an
   axe. That flow against the hovel column is the real test of the tier 1 band.

## Tier 2, the timber tier (0.27.0)

Planks unlock at tier 2 in `resources.json`, so tier 2 is sawn timber, and every house
sleeps two. Priced by `tools/BlueprintForge` (`check`); `/ff buildings` in game is the
authoritative figure. No tier 2 income has been measured, so these are not checked against
anything a village earns yet; the lumberjack's daily wood at tier 1 and 2 is the number to
read in game before calling any of them too dear.

| Building | Pools | Total |
|---|---|---|
| house-emberkin-a | 87.5 wood, 102.5 earth | 190 |
| house-emberkin-b | 42.5 wood, 86.5 earth | 129 |
| house-emberkin-c | 103.5 wood, 85 earth | 188.5 |
| house-norman-a | 192.5 wood, 166 earth | 358.5 |
| house-norman-b | 189.5 wood, 164 earth | 353.5 |
| house-norman-c | 200.5 wood, 196 earth | 396.5 |
| house-norse-a | 302.5 wood, 31 earth | 333.5 |
| house-norse-b | 258 wood, 136.6 earth | 394.6 |
| house-norse-c | 223.5 wood, 31 earth | 254.5 |
| house-woodfolk-a | 234 wood, 88.4 earth | 322.4 |
| house-woodfolk-b | 239.5 wood, 104.1 earth | 343.6 |
| house-woodfolk-c | 202.5 wood, 103 earth | 305.5 |
| hall-emberkin | 125.5 wood, 127 earth | 252.5 |
| hall-norman | 315.5 wood, 330 earth | 645.5 |
| hall-norse | 384 wood, 31 earth | 415 |
| hall-woodfolk | 420 wood, 139.6 earth | 559.6 |
| storeshed | 185.5 wood | 185.5 |
| villagehearth | 164.5 wood | 164.5 |

Per bed a tier 2 house costs about what a tier 1 hovel does (two beds for 129 to 397,
against one for 102 to 216), so rebuilding at tier 2 is growth as much as it is quality.
Emberkin are again the cheapest, rammed earth being a cheap wall; Norman thatch is again
the dearest earth.
