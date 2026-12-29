<script setup lang="ts">
import { GroupSongInfo } from "../utils/summary_t";
import { computed } from "vue";
import { useOpData, versionKey } from "./op_common";
import OpBoard, { type OpRow } from "./OpBoard.vue";

// 版本时间序 (来源: Wiki 追加日順), 从新到旧
const versionOrder: [string, string, string][] = [
    ["CHUNITHM MATE",       "MATE", ""],
    ["CHUNITHM XVERSEX",    "XVERSEX","logo_xversex.png"],
    ["CHUNITHM XVERSE",     "XVERSE","logo_xverse.png"],
    ["CHUNITHM VERSE",      "VERSE","logo_verse.png"],
    ["CHUNITHM LUMINOUS PLUS","LUMINOUS+","logo_luminous_plus.png"],
    ["CHUNITHM LUMINOUS",   "LUMINOUS","logo_luminous.png"],
    ["CHUNITHM SUN PLUS",   "SUN+", "logo_sun_plus.png"],
    ["CHUNITHM SUN",        "SUN",  "logo_sun.png"],
    ["CHUNITHM NEW PLUS!!",  "NEW PLUS!!","logo_new_plus.png"],
    ["CHUNITHM NEW!!",      "NEW!!","logo_new.png"],
    ["CHUNITHM PARADISE LOST","PARADISE LOST","logo_paradise_lost.png"],
    ["CHUNITHM PARADISE",   "PARADISE","logo_paradise.png"],
    ["CHUNITHM CRYSTAL PLUS","CRYSTAL+","logo_crystal_plus.png"],
    ["CHUNITHM CRYSTAL",    "CRYSTAL","logo_crystal.png"],
    ["CHUNITHM AMAZON PLUS","AMAZON+","logo_amazon_plus.png"],
    ["CHUNITHM AMAZON",     "AMAZON","logo_amazon.png"],
    ["CHUNITHM STAR PLUS",  "STAR+","logo_star_plus.png"],
    ["CHUNITHM STAR",       "STAR", "logo_star.png"],
    ["CHUNITHM AIR PLUS",   "AIR+","logo_air_plus.png"],
    ["CHUNITHM AIR",        "AIR", "logo_air.png"],
    ["CHUNITHM PLUS",       "PLUS", "logo_chunithm_plus.png"],
    ["CHUNITHM",            "無印", "logo_chunithm.png"],
];

const { data_fetched, songs, filterBestOP, buildGroups } = useOpData();

const versions = new Map(versionOrder.map(([name, label, logo], index) =>
    [versionKey(name), { index, label, logo }] as const));

function stripChunithm(v: string): string {
    return v.replace(/^CHUNITHM\s*/i, "").trim();
}

const groups = computed(() => {
    const raw = buildGroups(songs.value, (s: GroupSongInfo) => versionKey(s.Item3.Version));
    return raw.sort((a, b) => {
        const ia = versions.get(a.label)?.index ?? versionOrder.length;
        const ib = versions.get(b.label)?.index ?? versionOrder.length;
        return ia - ib || a.label.localeCompare(b.label);
    });
});

const allBest = computed(() => filterBestOP(songs.value));

const rows = computed<OpRow[]>(() => groups.value.map(g => {
    const version = versions.get(g.label);
    const original = g.group[0].Item3.Version;
    return {
        label: version?.label ?? (stripChunithm(original) || original),
        group: g.group,
        scores: g.scores,
        logo: version?.logo ? `/assets/chunithm/pic/${version.logo}` : "",
    };
}));
</script>

<template>
    <OpBoard v-if="data_fetched" :charts="allBest.group" :scores="allBest.scores"
             :rows="rows"/>
</template>
