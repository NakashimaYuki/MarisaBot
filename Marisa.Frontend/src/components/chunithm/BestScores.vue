<script setup lang="ts">
import axios from "axios";
import {computed, ref} from "vue";
import {useRoute} from "vue-router";
import {shuffle} from "d3";
import {context_get} from "@/GlobalVars";
import ScoreCard from "@/components/chunithm/partial/ScoreCard.vue";
import {range} from "@/utils/list";
import {ToFixedNoRound} from "@/utils/str";
import {
    ChuOpSummary,
    ChuRatingPayload,
    computeSafeAverageRa,
    normalizeOpSummary,
    Score as ChuScore,
} from "@/components/chunithm/utils/best_t";

const route = useRoute();
const id = ref(route.query.id);
const b50Query = ref(route.query.b50);

const best = ref<ChuRatingPayload | null>(null);
const data_fetched = ref(false);
const avatarFallback = ref(false);

const FALLBACK_AVATAR = "/assets/chunithm/pic/logo.png";
const splitterOrder = shuffle(range(1, 17));

function cleanScores(arr: unknown): ChuScore[] {
    if (!Array.isArray(arr)) return [];
    return arr.filter((x): x is ChuScore => Boolean(x && typeof x === "object"));
}

const isB50 = computed(() => {
    if (best.value?.merged) return true;
    const q = b50Query.value;
    if (q !== undefined && q !== null && String(q) !== "" && String(q) !== "0" && String(q).toLowerCase() !== "false") {
        return true;
    }
    if (best.value?.IsB50 === true || best.value?.is_b50 === true) return true;
    if (best.value?.IsB50 === false || best.value?.is_b50 === false) return false;
    return cleanScores(best.value?.records?.n20).length > 0;
});

const isMerged = computed(() => Boolean(best.value?.merged));

const b30Records = computed<ChuScore[]>(() => {
    const rec = best.value?.records;
    if (!rec) return [];
    const primary = cleanScores(rec.b30);
    return primary.length > 0 ? primary : cleanScores(rec.best);
});

const n20Records = computed<ChuScore[]>(() => {
    const rec = best.value?.records;
    if (!rec) return [];
    const n20 = cleanScores(rec.n20);
    return n20.length > 0 ? n20 : cleanScores(rec.r10);
});

const primaryGridRecords = computed<ChuScore[]>(() => {
    if (!isMerged.value) return b30Records.value;
    return n20Records.value.length > 0 ? [...b30Records.value, ...n20Records.value] : b30Records.value;
});

const b30Avg = computed(() => computeSafeAverageRa(b30Records.value));
const n20Avg = computed(() => computeSafeAverageRa(n20Records.value));
const mergedAvg = computed(() => computeSafeAverageRa(primaryGridRecords.value));

const displayRating = computed(() => {
    const raw = Number(best.value?.rating);
    if (Number.isFinite(raw) && raw > 0) return raw;
    if (isMerged.value) return mergedAvg.value;
    const all = isB50.value ? [...b30Records.value, ...n20Records.value] : b30Records.value;
    return computeSafeAverageRa(all);
});

const displayTitle = computed(() => {
    const ft = best.value?.filtered_title?.trim();
    if (ft) return ft;
    return best.value?.title?.trim() || "";
});

const dataSourceLabel = computed(() => (best.value?.DataSource || best.value?.data_source || "").trim());

const primaryAvatarSrc = computed(() => {
    const explicit = (best.value?.avatarUrl || best.value?.avatar_url || "").trim();
    if (explicit) return explicit;
    const rawQq = best.value?.qq;
    if (rawQq !== undefined && rawQq !== null) {
        const qqStr = String(rawQq).trim();
        if (/^\d{5,15}$/.test(qqStr)) {
            return `https://q1.qlogo.cn/g?b=qq&nk=${qqStr}&s=640`;
        }
    }
    return FALLBACK_AVATAR;
});

const avatarSrc = computed(() => (avatarFallback.value ? FALLBACK_AVATAR : primaryAvatarSrc.value));
const isUsingLogoAvatar = computed(() => avatarSrc.value === FALLBACK_AVATAR);

function onAvatarError() {
    if (!avatarFallback.value) {
        avatarFallback.value = true;
    }
}

const opSummary = computed<ChuOpSummary | null>(() => {
    const raw = best.value as unknown as Record<string, unknown> | null;
    if (!raw) return null;
    return normalizeOpSummary(raw.op_summary ?? raw.opSummary);
});

function formatFixed(val: number, digits: number): string {
    return Number.isFinite(val) ? ToFixedNoRound(val, digits) : (digits === 1 ? "0.0" : "0.00");
}

function formatOp(val: number): string {
    return Number.isFinite(val)
        ? val.toLocaleString("en-US", {minimumFractionDigits: 2, maximumFractionDigits: 2})
        : "0.00";
}

function shortTierLabel(label?: string | null): string {
    if (!label) return "";
    const s = label.trim();
    if (!s) return "";
    if (s.includes("极") || s.includes("極")) return "虹(極)";
    if (s.includes("虹") || s.includes("彩")) return "虹";
    if (s.includes("铂") || s.includes("鉑") || s.includes("白金")) return "鉑";
    if (s.includes("金")) return "金";
    if (s.includes("银") || s.includes("銀")) return "銀";
    return s;
}

const opSummaryLine = computed(() => {
    const op = opSummary.value;
    if (!op) return "";
    const base = `OP: ${formatOp(op.current_op)} (${formatFixed(op.op_percent, 2)}%)`;
    const cur = shortTierLabel(op.current_tier);
    const next = shortTierLabel(op.next_tier);
    const parts: string[] = [base];
    if (cur && next) {
        const gapParts: string[] = [];
        if (op.op_to_next_tier != null && op.op_to_next_tier > 0) {
            gapParts.push(`还差 ${formatOp(op.op_to_next_tier)} OP`);
        }
        if (op.missing_rank_charts != null && op.missing_rank_charts > 0) {
            gapParts.push(`补分 ${op.missing_rank_charts} 谱`);
        }
        parts.push(gapParts.length > 0 ? `${cur}→${next} ${gapParts.join(" · ")}` : `${cur}→${next}`);
    } else if (next) {
        const gapText = op.op_to_next_tier != null && op.op_to_next_tier > 0
            ? `还差 ${formatOp(op.op_to_next_tier)} OP`
            : op.missing_rank_charts != null && op.missing_rank_charts > 0
                ? `补分 ${op.missing_rank_charts} 谱`
                : "待达 Rating";
        parts.push(`距 ${next} ${gapText}`);
    } else if (cur) {
        parts.push(`${cur} · 全底板制霸`);
    }
    return parts.join(" · ");
});

function buildDemoData(mode: string): ChuRatingPayload {
    const coverIds = [
        1000, 1001, 1002, 1003, 1004, 1005, 1006, 1007, 1008, 1009,
        1010, 1011, 1012, 1013, 1014, 1015, 1016, 1017, 1018, 1019,
        1020, 1021, 1022, 1023, 1024, 100, 101, 102, 10, 1000,
    ];
    const titles = [
        "Forsaken Tale", "Λzure Vixen", "To：Be Continued", "Prayer", "Regulus",
        "World Vanquisher", "End Time", "TiamaT:F minor", "Grievous Lady", "Blazing Air",
        "Fracture Ray", "Aegleseeker", "Tempestissimo", "Calamity Fortune", "Oshama Scramble!",
        "Elemental Creation", "Xevel", "Viyella's Tears", "macrocosmos", "parvorbital",
        "Luminous Flare", "Starlight Vision", "VERTeX", "Contrapasso -paradiso-", "ouroboros -twin stroke-",
        "Halcyon", "FREEDOM DiVE", "Finite", "Singularity", "Chronomia",
    ];

    const makeScore = (i: number, isNew: boolean, filteredUlt?: boolean): ChuScore => {
        const levelIndex = filteredUlt ? (i % 3 === 0 ? 4 : 3) : (i % 6 === 0 ? 4 : (i % 11 === 10 ? 2 : 3));
        const ds = Number((15.4 - (i % 14) * 0.1 - (isNew ? 0.2 : 0)).toFixed(1));
        let score = 1009450 - (i % 9) * 180;
        let fc = "alljustice";
        if (i % 5 === 0) {
            score = 1010000;
            fc = "alljusticecritical";
        } else if (i % 5 === 1) {
            score = 1010000;
            fc = "alljustice";
        } else if (i % 7 === 4 && !filteredUlt) {
            score = 1008250;
            fc = "fullcombo";
        } else if (i % 9 === 8 && !filteredUlt) {
            score = 1006420;
            fc = "";
        }
        const bonus = score >= 1009000 ? 2.15 : score >= 1007500 ? 2.0 + (score - 1007500) / 10000 : 1.5;
        const ra = Number((ds + bonus).toFixed(2));
        return {
            mid: coverIds[i % coverIds.length],
            title: titles[i % titles.length],
            ds,
            ra,
            score,
            fc,
            full_chain: i % 8 === 0 ? "fullchain2" : (i % 8 === 3 ? "fullchain" : ""),
            level: ds >= 15.0 ? "15" : ds >= 14.5 ? "14+" : "14",
            level_index: levelIndex,
            level_label: levelIndex === 4 ? "ULTIMA" : levelIndex === 2 ? "EXPERT" : "MASTER",
            Rank: score >= 1009000 ? "sssp" : score >= 1007500 ? "sss" : "ssp",
        };
    };

    if (mode === "filtered") {
        const b30 = Array.from({length: 10}, (_, i) => makeScore(i, false, true));
        const n20 = Array.from({length: 4}, (_, i) => makeScore(i + 10, true, true));
        const avgAll = computeSafeAverageRa([...b30, ...n20]);
        return {
            IsB50: true,
            DataSource: "Lxns",
            nickname: "Marisa ★",
            avatarUrl: FALLBACK_AVATAR,
            rating: Number(avgAll.toFixed(2)),
            filtered_title: "ULTIMA / 14+ AJ b50 · 14 首",
            merged: false,
            records: {b30, r10: n20},
            op_summary: {
                current_op: 14682.45,
                max_op: 14910.00,
                op_percent: 98.47,
                current_tier: "金底板",
                next_tier: "白金底板",
                next_tier_op_percent: 99.0,
                op_to_next_tier: 78.45,
                missing_rank_charts: 4,
                next_tier_min_rank: "S+",
            },
        };
    }

    if (mode === "merged") {
        const mergedList = Array.from({length: 16}, (_, i) => makeScore(i, false, true));
        return {
            IsB50: true,
            DataSource: "DivingFish",
            nickname: "Marisa ★",
            avatarUrl: FALLBACK_AVATAR,
            rating: Number(computeSafeAverageRa(mergedList).toFixed(2)),
            filtered_title: "AJC 精选合集 · 16 首",
            merged: true,
            records: {b30: mergedList, r10: []},
            op_summary: {
                current_op: 14886.10,
                max_op: 14910.00,
                op_percent: 99.84,
                current_tier: "虹(極)",
                next_tier: null,
                op_to_next_tier: 0,
                missing_rank_charts: 0,
            },
        };
    }

    const b30 = Array.from({length: 30}, (_, i) => makeScore(i, false));
    const n20 = Array.from({length: 20}, (_, i) => makeScore(i + 5, true));
    const overall = computeSafeAverageRa([...b30, ...n20]);
    return {
        IsB50: true,
        DataSource: "Lxns",
        nickname: "Marisa ★",
        avatarUrl: FALLBACK_AVATAR,
        rating: Number(overall.toFixed(2)),
        merged: false,
        records: {b30, r10: n20},
        op_summary: {
            current_op: 14682.45,
            max_op: 14910.00,
            op_percent: 98.47,
            current_tier: "金底板",
            next_tier: "白金底板",
            next_tier_op_percent: 99.0,
            op_to_next_tier: 78.45,
            missing_rank_charts: 4,
            next_tier_min_rank: "S+",
        },
    };
}

const hasDemoQuery = Object.prototype.hasOwnProperty.call(route.query, "demo");
const demoParam = route.query.demo;
const isDemo = hasDemoQuery
    && String(demoParam ?? "").trim().toLowerCase() !== "false"
    && String(demoParam ?? "").trim() !== "0";

if (isDemo) {
    const mode = typeof demoParam === "string" ? demoParam.trim().toLowerCase() : "b50";
    best.value = buildDemoData(mode || "b50");
    data_fetched.value = true;
} else {
    axios.get(context_get, {params: {id: id.value, name: "rating"}})
        .then(res => {
            best.value = (typeof res.data === "string" ? JSON.parse(res.data) : res.data) as ChuRatingPayload;
            data_fetched.value = true;
        });
}
</script>

<template>
    <template v-if="data_fetched && best">
        <div
            style="background-image: url('/assets/chunithm/pic/bg.png')"
            class="p-10 bg-center bg-cover flex flex-col gap-5 rounded-3xl items-center relative -z-50"
        >
            <img src="/assets/chunithm/pic/kv_pc.png" class="absolute -z-10" alt="bg_ch">
            <div class="bg-mask"></div>
            <div class="h-[800px] text-5xl flex w-full bg-top bg-cover relative">
                <img
                    src="/assets/chunithm/pic/kv_logo.png"
                    class="absolute object-cover right-0 w-[550px] mt-5 z-10"
                    alt="logo"
                >
                <div class="info-card">
                    <div class="avatar" :class="{ 'mirror-logo': isUsingLogoAvatar }">
                        <img :src="avatarSrc" @error="onAvatarError" alt="avatar">
                    </div>
                    <div class="info-card-detail shrink">
                        <div class="nickname font-osu-web">
                            {{ best.nickname }}
                        </div>
                        <div class="flex flex-col gap-1">
                            <div class="flex gap-2">
                                <div class="my-2 w-[15px] bg-black shrink-0"></div>
                                <div class="text-[50px]">RATING: {{ formatFixed(displayRating, 2) }}</div>
                            </div>
                            <div class="flex gap-2" v-if="displayTitle">
                                <div class="my-2 w-[15px] bg-amber-400 shrink-0"></div>
                                <div class="text-[33px] font-osu-web">{{ displayTitle }}</div>
                            </div>
                            <div class="flex gap-2 min-w-0" v-if="opSummaryLine">
                                <div class="my-1.5 w-[15px] bg-sky-400 shrink-0"></div>
                                <div class="text-[26px] font-console whitespace-nowrap overflow-hidden text-ellipsis">{{ opSummaryLine }}</div>
                            </div>
                            <div class="flex gap-5 items-end">
                                <div class="min-w-[230px]">
                                    <template v-if="isMerged">
                                        <div class="flex gap-2 font-console">
                                            <div class="my-1 w-[15px] bg-gray-500 shrink-0"></div>
                                            <div class="text-[33px] whitespace-nowrap">
                                                AVG: {{ formatFixed(mergedAvg, 2) }}
                                            </div>
                                        </div>
                                    </template>
                                    <template v-else>
                                        <div class="flex gap-2 font-console">
                                            <div class="my-1 w-[15px] bg-gray-500 shrink-0"></div>
                                            <div class="text-[33px] whitespace-nowrap">
                                                B30: {{ formatFixed(b30Avg, 2) }}
                                            </div>
                                        </div>
                                        <div class="flex gap-2 font-console" v-if="isB50">
                                            <div class="my-1 w-[15px] bg-gray-500 shrink-0"></div>
                                            <div class="text-[33px] whitespace-nowrap">
                                                N20: {{ formatFixed(n20Avg, 2) }}
                                            </div>
                                        </div>
                                    </template>
                                </div>
                                <div class="datasource" v-if="dataSourceLabel">
                                    {{ dataSourceLabel }}
                                </div>
                            </div>
                        </div>
                    </div>
                </div>
            </div>

            <div class="grid grid-cols-5-chu card-gap">
                <score-card
                    v-for="(data, i) in primaryGridRecords"
                    :key="`b-${data.mid}-${data.level_index}-${i}`"
                    :score="data"
                    :index="i + 1"
                />
            </div>

            <template v-if="isB50 && !isMerged">
                <div class="flex w-full justify-between">
                    <div class="splitter-img-box" v-for="i in splitterOrder" :key="i">
                        <img :src="`/assets/chunithm/pic/ch_${i}.png`" class="-scale-x-100" alt="分割线">
                    </div>
                </div>
                <div v-if="n20Records.length > 0" class="grid grid-cols-5-chu card-gap">
                    <score-card
                        v-for="(data, i) in n20Records"
                        :key="`n-${data.mid}-${data.level_index}-${i}`"
                        :score="data"
                        :index="i + 1"
                    />
                </div>
            </template>
        </div>
    </template>
</template>

<style scoped lang="postcss">
.grid-cols-5-chu {
    grid-template-columns: repeat(5, minmax(400px, 400px));
}

.card-gap {
    gap: 2rem;
}

.splitter-img-box {
    @apply flex justify-center;
    width: 125px;
    height: 125px;

    img {
        width: auto;
        height: 100%;
        object-fit: cover;
    }
}

.datasource {
    @apply font-arial italic text-gray-400 text-opacity-40;
    @apply overflow-hidden overflow-ellipsis text-nowrap;
    font-size: 70px;
    font-weight: bolder;
}

.nickname {
    @apply overflow-hidden overflow-ellipsis text-nowrap font-bold;
    font-size: 80px;
}

.info-card {
    @apply w-fit h-fit flex bg-cover bg-center mt-16 shadow-xl;
    @apply bg-opacity-60 bg-black;
    border-radius: 5rem;
    max-width: 1500px;
    min-width: 800px;
    padding-right: 44px;
}

.info-card-detail {
    @apply text-white my-12 flex flex-col place-content-between;
    @apply font-osu-web;
    min-width: 0;
    max-width: 1110px;
}

.avatar {
    @apply bg-gray-400 bg-opacity-75 rounded-full m-5 overflow-hidden shrink-0;
    width: 300px;
    height: 300px;
    min-width: 300px;

    img {
        @apply w-full h-full object-cover;
    }
}

.avatar.mirror-logo {
    @apply -scale-x-100;
}

.bg-mask {
    @apply absolute inset-0;
    background-image: linear-gradient(to bottom, #ffffff00 0%, #ffffff00 28%, #ffffff6f 30%, #ffffff6f 100%);
}
</style>
