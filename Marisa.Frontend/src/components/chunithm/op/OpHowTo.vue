<script setup lang="ts">
import axios from "axios";
import {computed, ref} from "vue";
import {useRoute} from "vue-router";
import {context_get} from "@/GlobalVars";
import MaiCardShell from "@/components/maimai/MaiCardShell.vue";
import ChartChip from "@/components/chunithm/partial/ChartChip.vue";
import {bgKeyOf, tallCardBackground, themeMainOf} from "@/components/maimai/utils/song_card";
import {chartSurface} from "@/components/chunithm/utils/song-card";
import {
    normalizeOpHowToData,
    normalizeTierKey,
    OpHowToData,
    OpHowToMissingChart,
    OpHowToTierItem,
    PossessionTierKey,
} from "@/components/chunithm/utils/op_howto_t";
import {formatScore} from "@/components/chunithm/utils/score";

const route = useRoute();
const id = ref(route.query.id);

const data = ref<OpHowToData | null>(null);
const loaded = ref(false);
const errorMsg = ref("");
const avatarFallback = ref(false);

const FALLBACK_AVATAR = "/assets/chunithm/pic/logo.png";

// 与 OpBoard.vue / ChuSongScore.vue 同一套 MASTER 主题深紫底色体系
const bgKey = bgKeyOf(3, false);
const accent = themeMainOf(3, false);
const background = tallCardBackground(bgKey, accent);

const TIER_RAIL_COLORS: Record<PossessionTierKey, string> = {
    silver: "#cbd5e1",
    gold: "#fbbf24",
    platinum: "#e2e8f0",
    rainbow: "#c64fe4",
    rainbow_extreme: "#fde68a",
};

const primaryAvatarUrl = computed(() => {
    const explicit = (data.value?.avatarUrl || "").trim();
    if (explicit) return explicit;
    const rawQq = data.value?.qq;
    if (rawQq !== undefined && rawQq !== null) {
        const qqStr = String(rawQq).trim();
        if (/^\d{5,15}$/.test(qqStr)) {
            return `https://q1.qlogo.cn/g?b=qq&nk=${qqStr}&s=640`;
        }
    }
    return FALLBACK_AVATAR;
});

const avatarSrc = computed(() => (avatarFallback.value ? FALLBACK_AVATAR : primaryAvatarUrl.value));

function onAvatarError() {
    if (!avatarFallback.value) avatarFallback.value = true;
}

const highestAchievedTier = computed<OpHowToTierItem | null>(() => {
    const list = data.value?.achievedTiers ?? [];
    return list.length > 0 ? list[list.length - 1] : null;
});

function tierRailColor(tier: OpHowToTierItem | null | undefined): string {
    if (!tier) return accent;
    return TIER_RAIL_COLORS[normalizeTierKey(tier.key, tier.name)] ?? accent;
}

function tierBadgeClass(tier: OpHowToTierItem): string {
    return `badge-${normalizeTierKey(tier.key, tier.name)}`;
}

// 采用与 OverPower.vue 一致的档位配色，展示玩家当前 M/U Rank 完成度分布
const rankMetrics = computed(() => {
    const d = data.value;
    if (!d) return [];
    const total = Math.max(1, d.totalMuCharts);
    const rc = d.rankCounts;
    const make = (key: string, label: string, count: number, color: string) => ({
        key,
        label,
        count,
        pct: Math.min(100, (count / total) * 100),
        color,
    });
    return [
        make("s", "≥ S", rc.s, "#f3f4f6"),
        make("sp", "≥ S+", rc.sp, "#93c5fd"),
        make("ss", "≥ SS", rc.ss, "#60a5fa"),
        make("sss", "≥ SSS", rc.sss, "#fbbf24"),
        make("aj", "AJ", rc.aj, "#fcd34d"),
        make("ajc", "AJC", rc.ajc, "#fde68a"),
    ];
});

// 与 OverPower.vue 同款分段条：按 M/U 谱面最高档位拆分为 AJC / SSS / SS / S / OTH
const completionSegments = computed(() => {
    const d = data.value;
    if (!d || d.totalMuCharts <= 0) return [];
    const total = d.totalMuCharts;
    const rc = d.rankCounts;
    const ajc = Math.min(total, Math.max(0, rc.ajc));
    const sss = Math.max(0, Math.min(total, rc.sss) - ajc);
    const ss = Math.max(0, Math.min(total, rc.ss) - Math.min(total, rc.sss));
    const s = Math.max(0, Math.min(total, rc.s) - Math.min(total, rc.ss));
    const oth = Math.max(0, total - Math.min(total, rc.s));
    return [
        {key: "ajc", label: "AJC", n: ajc, color: "#fde68a", darkText: true},
        {key: "sss", label: "SSS", n: sss, color: "#fbbf24", darkText: true},
        {key: "ss", label: "SS", n: ss, color: "#60a5fa", darkText: true},
        {key: "s", label: "S", n: s, color: "#e5e7eb", darkText: true},
        {key: "oth", label: "OTH", n: oth, color: "#6b7280", darkText: false},
    ].filter(seg => seg.n > 0);
});

const missingChartsSentence = computed(() => {
    const nt = data.value?.nextTier;
    if (!nt || nt.missingRankChartCount <= 0) return "";
    const targetRank = nt.tier.requiredRank;
    const samples = nt.sampleMissingCharts.slice(0, 3);
    const quoted = samples.map(c => `「${c.title}」`).join("");
    if (!quoted) {
        return `还需要把 ${nt.missingRankChartCount} 张谱面的成绩提高到 ${targetRank}`;
    }
    if (nt.missingRankChartCount > samples.length) {
        return `还需要把${quoted}等 ${nt.missingRankChartCount} 张谱面的成绩提高到 ${targetRank}`;
    }
    return `还需要把${quoted}共 ${nt.missingRankChartCount} 张谱面的成绩提高到 ${targetRank}`;
});

function tierBriefCondition(t: OpHowToTierItem): string {
    if (t.conditionSummary && t.conditionSummary.trim()) return t.conditionSummary.trim();
    const parts: string[] = [];
    parts.push(`Ra ≥ ${t.requiredRating.toFixed(2)}`);
    parts.push(`M/U ≥ ${t.requiredRank}`);
    parts.push(t.requiredOpPercent != null ? `OP ≥ ${t.requiredOpPercent.toFixed(2)}%` : "无 OP 率门槛");
    return parts.join(" · ");
}

function chartChipData(ch: OpHowToMissingChart) {
    const levelName = (ch.levelLabel || (ch.levelIndex === 4 ? "ULTIMA" : ch.levelIndex === 2 ? "EXPERT" : "MASTER")).toUpperCase();
    const ds = Number.isFinite(ch.constant) && ch.constant > 0 ? ch.constant.toFixed(1) : "—";
    return {LevelName: levelName, LevelStr: ds};
}

function formatOp(v: number | null | undefined): string {
    if (v == null || !Number.isFinite(v)) return "0.00";
    return v.toLocaleString("en-US", {minimumFractionDigits: 2, maximumFractionDigits: 2});
}

function buildDemoData(mode: string): OpHowToData {
    const tierSilver: OpHowToTierItem = {
        key: "silver",
        name: "银底板",
        shortName: "銀",
        requiredRating: 16.00,
        requiredRank: "S",
        requiredMinScore: 975000,
        requiredOpPercent: null,
    };
    const tierGold: OpHowToTierItem = {
        key: "gold",
        name: "金底板",
        shortName: "金",
        requiredRating: 16.00,
        requiredRank: "S",
        requiredMinScore: 975000,
        requiredOpPercent: 97.50,
    };
    const tierPlatinum: OpHowToTierItem = {
        key: "platinum",
        name: "白金底板",
        shortName: "鉑",
        requiredRating: 16.00,
        requiredRank: "S+",
        requiredMinScore: 990000,
        requiredOpPercent: 99.00,
    };
    const tierRainbow: OpHowToTierItem = {
        key: "rainbow",
        name: "彩底板",
        shortName: "虹",
        requiredRating: 16.00,
        requiredRank: "SS",
        requiredMinScore: 1000000,
        requiredOpPercent: 99.50,
    };
    const tierExtreme: OpHowToTierItem = {
        key: "rainbow_extreme",
        name: "彩·极底板",
        shortName: "虹(極)",
        requiredRating: 17.00,
        ratingNote: "推定/未公开，实际达标必超 17.00",
        requiredRank: "SSS",
        requiredMinScore: 1007500,
        requiredOpPercent: 99.75,
    };

    if (mode === "all_done") {
        return {
            nickname: "Marisa ★",
            avatarUrl: FALLBACK_AVATAR,
            dataSource: "Lxns",
            currentRating: 17.42,
            currentOp: 14886.10,
            maxOp: 14910.00,
            opPercent: 99.84,
            totalMuCharts: 1182,
            totalOpSongs: 1095,
            minRankAchieved: "SSS",
            rankCounts: {
                s: 1182,
                sp: 1182,
                ss: 1182,
                ssp: 1182,
                sss: 1182,
                sssp: 1140,
                aj: 1092,
                ajc: 642,
            },
            achievedTiers: [tierSilver, tierGold, tierPlatinum, tierRainbow, tierExtreme],
            nextTier: null,
            remainingUnachievedTiers: [],
        };
    }

    if (mode === "no_aj_reach") {
        return {
            nickname: "Marisa ★",
            avatarUrl: FALLBACK_AVATAR,
            dataSource: "Lxns",
            currentRating: 17.18,
            currentOp: 14842.00,
            maxOp: 14910.00,
            opPercent: 99.54,
            totalMuCharts: 1182,
            totalOpSongs: 1095,
            minRankAchieved: "SS+",
            rankCounts: {
                s: 1182,
                sp: 1182,
                ss: 1182,
                ssp: 1182,
                sss: 1179,
                sssp: 1086,
                aj: 960,
                ajc: 190,
            },
            achievedTiers: [tierSilver, tierGold, tierPlatinum, tierRainbow],
            nextTier: {
                tier: tierExtreme,
                ratingMet: true,
                requiredRating: 17.00,
                ratingGap: 0,
                ratingAdvisory: true,
                missingRankChartCount: 3,
                sampleMissingCharts: [
                    {songId: 1000, title: "Forsaken Tale", levelIndex: 4, levelLabel: "ULTIMA", constant: 15.4, score: 1006820, rank: "SS+"},
                    {songId: 1001, title: "Λzure Vixen", levelIndex: 3, levelLabel: "MASTER", constant: 15.3, score: 1007150, rank: "SS+"},
                    {songId: 1002, title: "To：Be Continued", levelIndex: 3, levelLabel: "MASTER", constant: 15.2, score: 1007310, rank: "SS+"},
                ],
                targetOpPercent: 99.75,
                targetOpValue: 14872.73,
                opNeeded: 30.73,
                opMet: false,
                minAjcCharts: 14,
                maxAjcCharts: 123,
                canReachWithoutAjc: false,
                minAjCharts: 0,
                maxAjCharts: 0,
            },
            remainingUnachievedTiers: [],
        };
    }

    return {
        nickname: "Marisa ★",
        avatarUrl: FALLBACK_AVATAR,
        dataSource: "Lxns",
        currentRating: 16.68,
        currentOp: 14682.45,
        maxOp: 14910.00,
        opPercent: 98.47,
        totalMuCharts: 1182,
        totalOpSongs: 1095,
        minRankAchieved: "S",
        rankCounts: {
            s: 1182,
            sp: 1178,
            ss: 1152,
            ssp: 1098,
            sss: 986,
            sssp: 684,
            aj: 412,
            ajc: 86,
        },
        achievedTiers: [tierSilver, tierGold],
        nextTier: {
            tier: tierPlatinum,
            ratingMet: true,
            requiredRating: 16.00,
            ratingGap: 0,
            ratingAdvisory: false,
            missingRankChartCount: 4,
            sampleMissingCharts: [
                {songId: 1000, title: "Forsaken Tale", levelIndex: 4, levelLabel: "ULTIMA", constant: 15.4, score: 984250, rank: "S"},
                {songId: 1001, title: "To：Be Continued", levelIndex: 3, levelLabel: "MASTER", constant: 15.3, score: 986900, rank: "S"},
                {songId: 1002, title: "Λzure Vixen", levelIndex: 3, levelLabel: "MASTER", constant: 15.2, score: 988410, rank: "S"},
            ],
            targetOpPercent: 99.00,
            targetOpValue: 14760.90,
            opNeeded: 78.45,
            opMet: false,
            minAjcCharts: 19,
            maxAjcCharts: 64,
            canReachWithoutAjc: true,
            minAjCharts: 23,
            maxAjCharts: 88,
        },
        remainingUnachievedTiers: [tierRainbow, tierExtreme],
    };
}

const hasDemoQuery = Object.prototype.hasOwnProperty.call(route.query, "demo");
const demoParam = route.query.demo;
const isDemo = hasDemoQuery
    && String(demoParam ?? "").trim().toLowerCase() !== "false"
    && String(demoParam ?? "").trim() !== "0";

if (isDemo) {
    const mode = typeof demoParam === "string" ? demoParam.trim().toLowerCase() : "default";
    data.value = buildDemoData(mode || "default");
    loaded.value = true;
} else {
    axios.get(context_get, {params: {id: id.value, name: "opHowTo"}})
        .then(res => {
            data.value = normalizeOpHowToData(res.data);
        })
        .catch(err => {
            if (axios.isAxiosError(err) && err.response) {
                errorMsg.value = `${err.response.status}: ${err.response.data?.message ?? err.message}`;
            } else {
                errorMsg.value = err instanceof Error ? err.message : "加载 OP 持板指南失败";
            }
        })
        .finally(() => {
            loaded.value = true;
        });
}
</script>

<template>
    <template v-if="loaded">
        <MaiCardShell
            v-if="data && !errorMsg"
            :bg-key="bgKey"
            :accent="accent"
            :background="background"
            :width="960"
            pad-bottom="pb-9"
            :style="{ '--accent': accent }"
            class="chu-theme chu-op-howto"
        >
            <!-- Top Eyebrow (matches OpBoard.vue) -->
            <div class="top-row">
                <div class="eyebrow">MARISA BOT · OVER POWER</div>
                <div v-if="data.dataSource" class="eyebrow-source">{{ data.dataSource.toUpperCase() }}</div>
            </div>

            <!-- Section 1: 玩家当前 OP 与 Rank 完成度状态 -->
            <section class="status-card mai-accent-rail" :style="{ '--rail-color': accent }">
                <div class="status-top">
                    <div class="player-box">
                        <img :src="avatarSrc" @error="onAvatarError" alt="avatar" class="player-avatar">
                        <div class="player-info">
                            <h1 class="player-name">{{ data.nickname }}</h1>
                            <div class="player-meta">
                                <span class="meta-item">RATING <b>{{ data.currentRating.toFixed(2) }}</b></span>
                                <span class="meta-sep">·</span>
                                <span class="meta-item">M/U <b>{{ data.totalMuCharts }}</b> 谱<template v-if="data.totalOpSongs">（{{ data.totalOpSongs }} 曲）</template></span>
                                <span class="meta-sep">·</span>
                                <span class="meta-item">最低 Rank <b class="text-amber">{{ data.minRankAchieved }}</b></span>
                            </div>
                            <div class="player-plate-line">
                                <span class="plate-label">当前底板</span>
                                <span v-if="highestAchievedTier" class="tier-tag" :class="tierBadgeClass(highestAchievedTier)">
                                    {{ highestAchievedTier.shortName }} · {{ highestAchievedTier.name }}
                                </span>
                                <span v-else class="tier-tag badge-none">暂未达成</span>
                            </div>
                        </div>
                    </div>

                    <!-- Native OpBoard-style OP fraction + percentage -->
                    <div class="op-summary-right">
                        <div class="op-frac">
                            <b>{{ formatOp(data.currentOp) }}</b>
                            <i></i>
                            <span>{{ formatOp(data.maxOp) }}</span>
                        </div>
                        <div class="op-percent">
                            {{ data.opPercent.toFixed(2) }}<small>%</small>
                        </div>
                    </div>
                </div>

                <!-- Flat OverPower-style segmented completion bar -->
                <div v-if="completionSegments.length > 0" class="comp-bar">
                    <div
                        v-for="seg in completionSegments"
                        :key="seg.key"
                        class="comp-seg"
                        :class="{ 'light-text': !seg.darkText }"
                        :style="{ flexGrow: seg.n, background: seg.color }"
                    >
                        <span v-if="seg.n / Math.max(1, data.totalMuCharts) > 0.08">
                            {{ seg.label }} <b>{{ seg.n }}</b>
                        </span>
                    </div>
                </div>

                <!-- Compact 6-column Rank / FC counts -->
                <div class="rank-strip">
                    <div v-for="m in rankMetrics" :key="m.key" class="rank-item">
                        <span class="ri-label" :style="{ color: m.color }">{{ m.label }}</span>
                        <span class="ri-val"><b>{{ m.count }}</b><small>/{{ data.totalMuCharts }}</small></span>
                    </div>
                </div>
            </section>

            <!-- Section 2: 已达成底板条件（简略） -->
            <section class="howto-section">
                <div class="song-section">
                    <span class="section-tag">已达成底板</span>
                    <span class="section-subtitle">ACHIEVED</span>
                    <div class="section-rule"></div>
                    <span class="chart-count">{{ data.achievedTiers.length }} / 5</span>
                </div>

                <div v-if="data.achievedTiers.length > 0" class="achieved-grid">
                    <div
                        v-for="tier in data.achievedTiers"
                        :key="tier.key"
                        class="achieved-row mai-accent-rail"
                        :style="{ '--rail-color': tierRailColor(tier) }"
                    >
                        <span class="tier-tag" :class="tierBadgeClass(tier)">{{ tier.shortName }}</span>
                        <span class="ar-name">{{ tier.name }}</span>
                        <span class="ar-cond">{{ tierBriefCondition(tier) }}</span>
                        <span class="ar-check">✓</span>
                    </div>
                </div>
                <div v-else class="empty-row">
                    暂未达成任何底板 — 首个目标：银底板（Rating ≥ 16.00 · M/U 全谱面 ≥ S）
                </div>
            </section>

            <!-- Section 3: 下一个可达成的底板条件（详细） -->
            <section class="howto-section">
                <div class="song-section">
                    <span class="section-tag">{{ data.nextTier ? '下一目标底板' : '底板制霸' }}</span>
                    <span class="section-subtitle">{{ data.nextTier ? 'NEXT TARGET' : 'ALL COMPLETE' }}</span>
                    <div class="section-rule"></div>
                </div>

                <div
                    v-if="data.nextTier"
                    class="next-card mai-accent-rail"
                    :style="{ '--rail-color': tierRailColor(data.nextTier.tier) }"
                >
                    <!-- Header: Target Tier & Rating check -->
                    <div class="next-top">
                        <div class="next-id">
                            <span class="tier-tag tier-tag-lg" :class="tierBadgeClass(data.nextTier.tier)">
                                {{ data.nextTier.tier.shortName }}
                            </span>
                            <div>
                                <div class="next-title">{{ data.nextTier.tier.name }}</div>
                                <div class="next-cond">{{ tierBriefCondition(data.nextTier.tier) }}</div>
                            </div>
                        </div>

                        <div class="rating-check-col">
                            <span
                                class="rating-status"
                                :class="data.nextTier.ratingMet ? 'is-ok' : 'is-miss'"
                            >
                                <template v-if="data.nextTier.ratingMet">
                                    Rating ≥ {{ data.nextTier.requiredRating.toFixed(2) }} ✓
                                </template>
                                <template v-else>
                                    Rating ≥ {{ data.nextTier.requiredRating.toFixed(2) }}（还差 {{ data.nextTier.ratingGap.toFixed(2) }}）
                                </template>
                            </span>
                            <span v-if="data.nextTier.tier.ratingNote" class="rating-note">
                                {{ data.nextTier.tier.ratingNote }}
                            </span>
                        </div>
                    </div>

                    <!-- (1) 成绩提升需求 -->
                    <div class="sub-block">
                        <div class="sub-head">
                            <span class="sub-idx">01</span>
                            <span class="sub-title">成绩提升需求</span>
                            <span class="sub-meta">M/U 全谱面 ≥ {{ data.nextTier.tier.requiredRank }}</span>
                        </div>

                        <div v-if="data.nextTier.missingRankChartCount === 0" class="done-line">
                            ✓ 全部 M/U 谱面已达成 {{ data.nextTier.tier.requiredRank }}（{{ formatScore(data.nextTier.tier.requiredMinScore) }}）
                        </div>
                        <template v-else>
                            <div class="req-text">{{ missingChartsSentence }}</div>
                            <div v-if="data.nextTier.sampleMissingCharts.length > 0" class="missing-list">
                                <div
                                    v-for="(ch, idx) in data.nextTier.sampleMissingCharts.slice(0, 3)"
                                    :key="`${ch.songId}-${ch.levelIndex}-${idx}`"
                                    class="missing-row mai-accent-rail"
                                    :style="chartSurface(ch.levelIndex, 30)"
                                >
                                    <ChartChip :chart="chartChipData(ch)" :level-chars="4"/>
                                    <span class="mr-title">{{ ch.title }}</span>
                                    <span class="mr-score">{{ ch.score > 0 ? formatScore(ch.score) : '未游玩' }}</span>
                                </div>
                            </div>
                        </template>
                    </div>

                    <!-- (2) OP 提升需求 -->
                    <div class="sub-block">
                        <div class="sub-head">
                            <span class="sub-idx">02</span>
                            <span class="sub-title">OP 提升需求</span>
                            <span v-if="data.nextTier.targetOpPercent != null" class="sub-meta">
                                目标 {{ formatOp(data.nextTier.targetOpValue) }}（{{ data.nextTier.targetOpPercent.toFixed(2) }}%）
                            </span>
                            <span v-else class="sub-meta">无 OP 率要求</span>
                        </div>

                        <div v-if="data.nextTier.targetOpPercent == null" class="done-line">
                            ✓ 银底板无额外 OP 率要求，达成 Rating 与全谱面 S 即可获板
                        </div>
                        <div v-else-if="data.nextTier.opMet || data.nextTier.opNeeded <= 0" class="done-line">
                            ✓ OP 已达标（目标 {{ formatOp(data.nextTier.targetOpValue) }} / {{ data.nextTier.targetOpPercent.toFixed(2) }}%）
                        </div>
                        <template v-else>
                            <div class="op-gap-line">
                                当前还需提升 <b>+{{ formatOp(data.nextTier.opNeeded) }} OP</b>
                            </div>

                            <div class="route-grid">
                                <div class="route-box mai-accent-rail" style="--rail-color: #fde68a">
                                    <div class="route-head">
                                        <span class="route-name">AJC 路线</span>
                                        <span class="route-sub">满分 1,010,000</span>
                                    </div>
                                    <div class="route-item">
                                        <span>至少 AJC</span>
                                        <b class="val-gold">{{ data.nextTier.minAjcCharts }}</b>
                                        <span>张谱面</span>
                                    </div>
                                    <div class="route-item">
                                        <span>至多 AJC</span>
                                        <b class="val-gold">{{ data.nextTier.maxAjcCharts }}</b>
                                        <span>张谱面</span>
                                    </div>
                                </div>

                                <div class="route-box mai-accent-rail" style="--rail-color: #7dd3fc">
                                    <div class="route-head">
                                        <span class="route-name">不 AJC（约 AJ）路线</span>
                                        <span class="route-sub">按扣 0.25 估算</span>
                                    </div>
                                    <template v-if="data.nextTier.canReachWithoutAjc">
                                        <div class="route-item">
                                            <span>至少大约 AJ</span>
                                            <b class="val-sky">{{ data.nextTier.minAjCharts }}</b>
                                            <span>张谱面</span>
                                        </div>
                                        <div class="route-item">
                                            <span>至多大约 AJ</span>
                                            <b class="val-sky">{{ data.nextTier.maxAjCharts }}</b>
                                            <span>张谱面</span>
                                        </div>
                                    </template>
                                    <div v-else class="route-unreachable">
                                        仅靠不 AJC 无法达到目标 OP，需要部分谱面达成 AJC
                                    </div>
                                </div>
                            </div>
                        </template>
                    </div>

                    <div class="rule-note">
                        注：同曲按最高定数计最大 OP；不 AJC 按扣 0.25 估算；至多张数含补分谱面且不重复。
                    </div>
                </div>

                <!-- All 5 Tiers Achieved -->
                <div v-else class="complete-card mai-accent-rail" style="--rail-color: #fde68a">
                    <span class="tier-tag tier-tag-lg badge-rainbow_extreme">虹(極)</span>
                    <div class="complete-body">
                        <div class="complete-title">全部 5 档底板已达成</div>
                        <div class="complete-desc">
                            当前 Rating {{ data.currentRating.toFixed(2) }} · OP {{ formatOp(data.currentOp) }}（{{ data.opPercent.toFixed(2) }}%）· M/U 全谱面 ≥ {{ data.minRankAchieved }}
                        </div>
                    </div>
                </div>
            </section>

            <!-- Section 4: 其余未达成的底板条件（简略） -->
            <section v-if="data.remainingUnachievedTiers.length > 0" class="howto-section">
                <div class="song-section">
                    <span class="section-tag">其余未达成</span>
                    <span class="section-subtitle">REMAINING TIERS</span>
                    <div class="section-rule"></div>
                    <span class="chart-count">{{ data.remainingUnachievedTiers.length }} TIERS</span>
                </div>

                <div class="tier-table">
                    <div class="tier-head">
                        <span>底板</span>
                        <span>RATING</span>
                        <span>M/U 最低 RANK</span>
                        <span>必要 OP 率</span>
                    </div>
                    <div
                        v-for="tier in data.remainingUnachievedTiers"
                        :key="tier.key"
                        class="tier-row mai-accent-rail"
                        :style="{ '--rail-color': tierRailColor(tier) }"
                    >
                        <div class="tr-name">
                            <span class="tier-tag" :class="tierBadgeClass(tier)">{{ tier.shortName }}</span>
                            <span>{{ tier.name }}</span>
                        </div>
                        <span class="tr-val">
                            ≥ {{ tier.requiredRating.toFixed(2) }}
                            <small v-if="tier.ratingNote" class="tr-note">（推定）</small>
                        </span>
                        <span class="tr-val">
                            <b>{{ tier.requiredRank }}</b>
                            <small class="tr-muted">（{{ formatScore(tier.requiredMinScore) }}）</small>
                        </span>
                        <span class="tr-val tr-op">
                            {{ tier.requiredOpPercent != null ? `${tier.requiredOpPercent.toFixed(2)}%` : '无要求' }}
                        </span>
                    </div>
                </div>
            </section>

            <footer class="howto-footer">
                <span class="footer-text">MARISA BOT · OVER POWER</span>
                <span class="footer-text">OP HOWTO</span>
            </footer>
        </MaiCardShell>

        <div v-else class="error-box">
            {{ errorMsg || '未能加载 OP 持板指南' }}
        </div>
    </template>
</template>

<style scoped lang="postcss" src="@/assets/css/maimai/song_card.pcss"/>
<style scoped lang="postcss" src="@/assets/css/chunithm/section.pcss"/>
<style scoped lang="postcss" src="@/assets/css/chunithm/theme.pcss"/>
<style scoped lang="postcss" src="@/assets/css/chunithm/summary.pcss"/>

<style scoped lang="postcss">
.chu-op-howto {
    font-family: 'Torus', 'Microsoft YaHei', 'PingFang SC', sans-serif;
}

/* 保持原版眉标风格，同时严格满足 >= 15px 抗糊下限 */
.top-row {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 16px;
}

.eyebrow,
.eyebrow-source {
    font: 700 15px/1 'Torus', sans-serif;
    letter-spacing: 0.24em;
    color: rgba(255, 255, 255, 0.68);
}

/* ── Section 1: Status Card ── */
.status-card {
    --rail-width: 4px;
    --rail-top: 14px;
    --rail-bottom: 14px;
    margin-top: 18px;
    padding: 20px 22px 18px 26px;
    border-radius: 12px;
    background: rgba(0, 0, 0, 0.38);
    border: 1px solid rgba(255, 255, 255, 0.12);
    display: flex;
    flex-direction: column;
    gap: 16px;
}

.status-top {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 20px;
}

.player-box {
    display: flex;
    align-items: center;
    gap: 18px;
    min-width: 0;
    flex: 1;
}

.player-avatar {
    width: 84px;
    height: 84px;
    border-radius: 10px;
    object-fit: cover;
    flex-shrink: 0;
    border: 1px solid rgba(255, 255, 255, 0.22);
    background: rgba(0, 0, 0, 0.4);
}

.player-info {
    min-width: 0;
    display: flex;
    flex-direction: column;
    gap: 6px;
}

.player-name {
    margin: 0;
    font-family: 'SEGA NewRodin', 'Microsoft YaHei', sans-serif;
    font-weight: 900;
    font-size: 32px;
    line-height: 1.15;
    color: #ffffff;
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

.player-meta {
    display: flex;
    align-items: center;
    flex-wrap: wrap;
    gap: 8px;
    font-size: 16px;
    font-weight: 700;
    color: rgba(255, 255, 255, 0.78);
    font-variant-numeric: tabular-nums;
}

.player-meta b {
    color: #ffffff;
    font-weight: 800;
}

.text-amber {
    color: #fde68a !important;
}

.meta-sep {
    color: rgba(255, 255, 255, 0.36);
}

.player-plate-line {
    display: flex;
    align-items: center;
    gap: 10px;
    margin-top: 2px;
}

.plate-label {
    font-size: 15px;
    font-weight: 700;
    color: rgba(255, 255, 255, 0.65);
}

/* Native OpBoard fraction + percentage */
.op-summary-right {
    flex-shrink: 0;
    display: flex;
    align-items: center;
    gap: 18px;
    font-variant-numeric: tabular-nums;
}

.op-frac {
    display: flex;
    flex-direction: column;
    align-items: stretch;
    text-align: center;
    line-height: 1;
}

.op-frac b {
    font-size: 30px;
    font-weight: 800;
    color: #ffffff;
}

.op-frac i {
    height: 2px;
    margin: 6px 0 5px;
    border-radius: 1px;
    background: rgba(255, 255, 255, 0.75);
}

.op-frac span {
    font-size: 18px;
    font-weight: 700;
    color: rgba(255, 255, 255, 0.65);
}

.op-percent {
    font-size: 42px;
    font-weight: 800;
    line-height: 1;
    color: #ffffff;
}

.op-percent small {
    font-size: 24px;
    font-weight: 700;
    color: rgba(255, 255, 255, 0.65);
    margin-left: 2px;
}

/* Flat OverPower-style segmented bar */
.comp-bar {
    display: flex;
    gap: 2px;
    height: 28px;
    border-radius: 8px;
    overflow: hidden;
    background: rgba(0, 0, 0, 0.35);
}

.comp-seg {
    display: flex;
    align-items: center;
    justify-content: center;
    flex-basis: 0;
    min-width: 0;
    overflow: hidden;
    white-space: nowrap;
    font: 700 15px/1 'Torus', sans-serif;
    color: rgba(20, 12, 30, 0.85);
}

.comp-seg b {
    margin-left: 4px;
    font-weight: 800;
    color: #14081f;
}

.comp-seg.light-text {
    color: rgba(255, 255, 255, 0.88);
}

.comp-seg.light-text b {
    color: #ffffff;
}

/* Compact 6-column rank strip */
.rank-strip {
    display: grid;
    grid-template-columns: repeat(6, minmax(0, 1fr));
    gap: 8px;
}

.rank-item {
    padding: 8px 10px;
    border-radius: 8px;
    background: rgba(255, 255, 255, 0.04);
    border: 1px solid rgba(255, 255, 255, 0.09);
    display: flex;
    flex-direction: column;
    gap: 4px;
    font-variant-numeric: tabular-nums;
}

.ri-label {
    font-size: 15px;
    font-weight: 800;
}

.ri-val b {
    font-size: 19px;
    font-weight: 800;
    color: #ffffff;
}

.ri-val small {
    font-size: 15px;
    font-weight: 700;
    color: rgba(255, 255, 255, 0.58);
}

/* ── Sections ── */
.howto-section {
    margin-top: 24px;
}

/* Restrained metallic tier tags (flat, zero neon glow) */
.tier-tag {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    min-width: 48px;
    padding: 3px 12px;
    border-radius: 6px;
    font-size: 15px;
    font-weight: 800;
    line-height: 1.25;
    white-space: nowrap;
}

.tier-tag-lg {
    min-width: 60px;
    padding: 6px 14px;
    font-size: 20px;
}

.badge-none { background: rgba(255, 255, 255, 0.10); color: rgba(255, 255, 255, 0.80); }
.badge-silver { background: #cbd5e1; color: #14081f; }
.badge-gold { background: #fbbf24; color: #1a1103; }
.badge-platinum { background: #e2e8f0; color: #14081f; }
.badge-rainbow { background: #c64fe4; color: #ffffff; }
.badge-rainbow_extreme { background: #fde68a; color: #14081f; }

/* ── Section 2: Achieved Tiers ── */
.achieved-grid {
    display: flex;
    flex-direction: column;
    gap: 8px;
}

.achieved-row {
    --rail-width: 4px;
    --rail-top: 10px;
    --rail-bottom: 10px;
    display: flex;
    align-items: center;
    gap: 14px;
    padding: 11px 18px 11px 22px;
    border-radius: 10px;
    background: rgba(0, 0, 0, 0.34);
    border: 1px solid rgba(255, 255, 255, 0.10);
}

.ar-name {
    font-size: 17px;
    font-weight: 800;
    color: #ffffff;
    min-width: 92px;
}

.ar-cond {
    flex: 1;
    font-size: 16px;
    font-weight: 700;
    color: rgba(255, 255, 255, 0.78);
    font-variant-numeric: tabular-nums;
}

.ar-check {
    font-size: 18px;
    font-weight: 900;
    color: #86efac;
}

.empty-row {
    padding: 14px 18px;
    border-radius: 10px;
    background: rgba(255, 255, 255, 0.04);
    border: 1px solid rgba(255, 255, 255, 0.10);
    color: rgba(255, 255, 255, 0.80);
    font-size: 16px;
    font-weight: 700;
}

/* ── Section 3: Next Target ── */
.next-card {
    --rail-width: 5px;
    --rail-top: 14px;
    --rail-bottom: 14px;
    padding: 20px 22px 18px 26px;
    border-radius: 12px;
    background: rgba(0, 0, 0, 0.42);
    border: 1px solid rgba(255, 255, 255, 0.15);
    display: flex;
    flex-direction: column;
    gap: 16px;
}

.next-top {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 16px;
    padding-bottom: 14px;
    border-bottom: 1px solid rgba(255, 255, 255, 0.10);
}

.next-id {
    display: flex;
    align-items: center;
    gap: 14px;
}

.next-title {
    font-size: 24px;
    font-weight: 900;
    color: #ffffff;
    line-height: 1.2;
}

.next-cond {
    margin-top: 3px;
    font-size: 15px;
    font-weight: 700;
    color: rgba(255, 255, 255, 0.74);
    font-variant-numeric: tabular-nums;
}

.rating-check-col {
    display: flex;
    flex-direction: column;
    align-items: flex-end;
    gap: 4px;
}

.rating-status {
    padding: 5px 14px;
    border-radius: 8px;
    font-size: 16px;
    font-weight: 800;
    font-variant-numeric: tabular-nums;
    background: rgba(255, 255, 255, 0.06);
    border: 1px solid rgba(255, 255, 255, 0.14);
}

.rating-status.is-ok {
    color: #86efac;
    border-color: rgba(134, 239, 172, 0.35);
}

.rating-status.is-miss {
    color: #fda4af;
    border-color: rgba(253, 164, 175, 0.35);
}

.rating-note {
    font-size: 15px;
    font-weight: 700;
    color: #fde68a;
}

.sub-block {
    padding: 14px 16px;
    border-radius: 10px;
    background: rgba(255, 255, 255, 0.04);
    border: 1px solid rgba(255, 255, 255, 0.09);
    display: flex;
    flex-direction: column;
    gap: 10px;
}

.sub-head {
    display: flex;
    align-items: center;
    gap: 10px;
}

.sub-idx {
    padding: 2px 9px;
    border-radius: 6px;
    background: rgba(255, 255, 255, 0.12);
    color: #ffffff;
    font-size: 15px;
    font-weight: 800;
}

.sub-title {
    font-size: 18px;
    font-weight: 800;
    color: #ffffff;
}

.sub-meta {
    margin-left: auto;
    font-size: 15px;
    font-weight: 700;
    color: rgba(255, 255, 255, 0.72);
    font-variant-numeric: tabular-nums;
}

.done-line {
    font-size: 16px;
    font-weight: 800;
    color: #86efac;
}

.req-text {
    font-size: 17px;
    font-weight: 800;
    color: #ffffff;
    line-height: 1.45;
}

/* Native ChuSongScore-style missing chart rows with ChartChip */
.missing-list {
    display: flex;
    flex-direction: column;
    gap: 8px;
}

.missing-row {
    --rail-width: 4px;
    --rail-top: 8px;
    --rail-bottom: 8px;
    display: flex;
    align-items: center;
    gap: 14px;
    height: 56px;
    padding: 0 16px 0 18px;
    border-radius: 10px;
    border: 1px solid rgba(255, 255, 255, 0.10);
}

.missing-row > .chart-chip {
    --chip-size: 15px;
    flex-shrink: 0;
}

.mr-title {
    flex: 1;
    min-width: 0;
    font-family: 'SEGA NewRodin', 'Microsoft YaHei', sans-serif;
    font-size: 17px;
    font-weight: 800;
    color: #ffffff;
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

.mr-score {
    flex-shrink: 0;
    font-size: 19px;
    font-weight: 800;
    color: #fde68a;
    font-variant-numeric: tabular-nums;
}

.op-gap-line {
    font-size: 17px;
    font-weight: 700;
    color: rgba(255, 255, 255, 0.85);
    font-variant-numeric: tabular-nums;
}

.op-gap-line b {
    font-size: 20px;
    font-weight: 900;
    color: #fde68a;
}

.route-grid {
    display: grid;
    grid-template-columns: repeat(2, minmax(0, 1fr));
    gap: 12px;
}

.route-box {
    --rail-width: 4px;
    --rail-top: 10px;
    --rail-bottom: 10px;
    padding: 13px 16px 13px 20px;
    border-radius: 10px;
    background: rgba(0, 0, 0, 0.34);
    border: 1px solid rgba(255, 255, 255, 0.10);
    display: flex;
    flex-direction: column;
    gap: 8px;
}

.route-head {
    display: flex;
    align-items: baseline;
    justify-content: space-between;
    gap: 8px;
    padding-bottom: 6px;
    border-bottom: 1px solid rgba(255, 255, 255, 0.08);
}

.route-name {
    font-size: 17px;
    font-weight: 800;
    color: #ffffff;
}

.route-sub {
    font-size: 15px;
    font-weight: 700;
    color: rgba(255, 255, 255, 0.62);
}

.route-item {
    display: flex;
    align-items: baseline;
    gap: 8px;
    font-size: 17px;
    font-weight: 700;
    color: rgba(255, 255, 255, 0.88);
    font-variant-numeric: tabular-nums;
}

.route-item b {
    font-size: 28px;
    font-weight: 900;
    line-height: 1.05;
}

.val-gold { color: #fde68a; }
.val-sky { color: #7dd3fc; }

.route-unreachable {
    font-size: 16px;
    font-weight: 800;
    color: #fda4af;
    line-height: 1.45;
}

.rule-note {
    font-size: 15px;
    font-weight: 600;
    color: rgba(255, 255, 255, 0.68);
    line-height: 1.5;
}

/* Complete Banner */
.complete-card {
    --rail-width: 5px;
    --rail-top: 12px;
    --rail-bottom: 12px;
    display: flex;
    align-items: center;
    gap: 18px;
    padding: 18px 22px 18px 26px;
    border-radius: 12px;
    background: rgba(0, 0, 0, 0.42);
    border: 1px solid rgba(253, 230, 138, 0.45);
}

.complete-title {
    font-size: 22px;
    font-weight: 900;
    color: #fde68a;
}

.complete-desc {
    margin-top: 4px;
    font-size: 16px;
    font-weight: 700;
    color: rgba(255, 255, 255, 0.85);
    font-variant-numeric: tabular-nums;
}

/* ── Section 4: Remaining Tiers (ChuSongScore table layout) ── */
.tier-table {
    --cols: 1.35fr 1.2fr 1.35fr 0.9fr;
    display: flex;
    flex-direction: column;
    gap: 8px;
}

.tier-head {
    display: grid;
    grid-template-columns: var(--cols);
    column-gap: 10px;
    padding: 0 18px 0 22px;
    font: 700 15px/1 'Torus', 'Microsoft YaHei', sans-serif;
    letter-spacing: 0.08em;
    color: rgba(255, 255, 255, 0.62);
}

.tier-row {
    --rail-width: 4px;
    --rail-top: 10px;
    --rail-bottom: 10px;
    display: grid;
    grid-template-columns: var(--cols);
    column-gap: 10px;
    align-items: center;
    padding: 12px 18px 12px 22px;
    border-radius: 10px;
    background: rgba(0, 0, 0, 0.34);
    border: 1px solid rgba(255, 255, 255, 0.10);
    font-variant-numeric: tabular-nums;
}

.tr-name {
    display: flex;
    align-items: center;
    gap: 10px;
    font-size: 17px;
    font-weight: 800;
    color: #ffffff;
}

.tr-val {
    font-size: 16px;
    font-weight: 700;
    color: rgba(255, 255, 255, 0.9);
}

.tr-note {
    font-size: 15px;
    color: #fde68a;
}

.tr-muted {
    font-size: 15px;
    color: rgba(255, 255, 255, 0.65);
}

.tr-op {
    font-size: 17px;
    font-weight: 800;
    color: #fde68a;
}

/* ── Footer (strict >= 15px override of song_card.pcss) ── */
.howto-footer {
    margin-top: 24px;
    display: flex;
    align-items: center;
    justify-content: space-between;
}

.howto-footer .footer-text {
    font-size: 15px;
    letter-spacing: 0.24em;
    color: rgba(255, 255, 255, 0.58);
}

.error-box {
    width: 960px;
    padding: 40px;
    background: #14081f;
    color: #fda4af;
    font-size: 22px;
    font-weight: 800;
    text-align: center;
}
</style>
