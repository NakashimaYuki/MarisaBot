<template>
    <section class="standings" :class="{enhanced}" :style="{'--accent': accent}">
        <header class="standings-head">
            <span class="standings-title">累计战绩<small>{{ rounds }} 轮</small></span>
            <span class="col-label rate-label">对位胜率</span>
            <span class="col-label">对位</span>
            <span class="col-label">参与</span>
        </header>
        <div v-for="({row, place}, index) in rankedStandings" :key="index" class="standing"
             :class="{left: row.Left, leader: enhanced && place === 1 && row.Rate != null && !row.Left}">
            <span class="standing-place" :style="{color: row.Left ? undefined : placeColor(place)}">{{ place ?? '—' }}</span>
            <span class="standing-name">
                <span :class="{'has-han': enhanced && /[㐀-鿿]/.test(row.Name)}" :title="enhanced ? row.Name : undefined">{{ row.Name }}</span>
                <small v-if="row.Left">已退出</small>
            </span>
            <div class="rate-track">
                <div v-if="!enhanced || row.Rate != null" class="rate-fill" :style="{width: percent(row) + '%'}"></div>
            </div>
            <b class="rate" :class="{empty: enhanced && row.Rate == null}">{{ row.Rate == null ? '—' : percent(row) }}<small v-if="row.Rate != null">%</small></b>
            <span class="record">{{ formatPoints(row.Wins) }}<i>/</i>{{ row.Matchups }}</span>
            <span class="rounds">{{ row.Rounds }}<i>/</i>{{ rounds }}</span>
        </div>
    </section>
</template>

<script setup lang="ts">
import {computed} from 'vue'
import {formatPoints, placeColor, type VersusStanding} from '@/components/versus/utils'

const props = defineProps<{standings: VersusStanding[]; rounds: number; accent: string; unrankedEmpty?: boolean; enhanced?: boolean}>()

const rankedStandings = computed(() => props.standings.map(row => ({row, place: placeOf(row)})))

function percent(row: VersusStanding) { return Math.round((row.Rate ?? 0) * 100) }
function placeOf(row: VersusStanding) {
    if (props.unrankedEmpty && row.Matchups === 0) return null
    return 1 + props.standings.filter(x => (x.Rate ?? -1) > (row.Rate ?? -1)).length
}
</script>

<style scoped lang="postcss">
.standings:where(:not(.enhanced)) { margin-top:22px; padding:16px 22px 12px; border:1px solid rgba(255,255,255,.14); border-radius:16px; background:linear-gradient(180deg,rgba(10,8,26,.62),rgba(10,8,26,.36)); }
:where(.standings:not(.enhanced)) {
    .standings-head,.standing { display:grid; grid-template-columns:34px minmax(0,1fr) 150px 66px 64px 50px; align-items:center; column-gap:12px; }
    .standings-head { padding-bottom:9px; margin-bottom:4px; border-bottom:1px solid rgba(255,255,255,.12); }
    .standings-title { grid-column:1 / 3; display:flex; align-items:baseline; gap:10px; font:700 17px 'Microsoft YaHei',sans-serif; letter-spacing:.12em; }
    .standings-title small { font-size:12px; letter-spacing:.04em; color:rgba(255,255,255,.45); }
    .col-label { font:700 11px 'Microsoft YaHei',sans-serif; color:rgba(255,255,255,.42); text-align:right; white-space:nowrap; }
    .rate-label { grid-column:3 / 5; }
    .standing { min-height:38px; }
    .standing + .standing { border-top:1px solid rgba(255,255,255,.06); }
    .standing-place { font:900 19px 'Torus',sans-serif; text-align:center; color:rgba(255,255,255,.5); }
    .standing-name { min-width:0; display:flex; align-items:center; gap:8px; font:700 16px 'Microsoft YaHei',sans-serif; }
    .standing-name>span { overflow:hidden; text-overflow:ellipsis; white-space:nowrap; }
    .standing-name small { flex-shrink:0; padding:1px 7px; border-radius:99px; background:rgba(255,255,255,.1); font-size:11px; color:rgba(255,255,255,.55); }
    .rate-track { height:6px; border-radius:99px; background:rgba(255,255,255,.1); overflow:hidden; }
    .rate-fill { height:100%; border-radius:99px; background:linear-gradient(90deg,color-mix(in srgb,var(--accent) 55%,transparent),var(--accent)); box-shadow:0 0 8px color-mix(in srgb,var(--accent) 50%,transparent); }
    .rate { text-align:right; font:900 21px 'Torus',sans-serif; font-variant-numeric:tabular-nums; }
    .rate small { margin-left:1px; font-size:12px; opacity:.6; }
    .record,.rounds { text-align:right; font:700 14px 'Torus',sans-serif; font-variant-numeric:tabular-nums; color:rgba(255,255,255,.72); }
    .record i,.rounds i { margin:0 2px; font-style:normal; color:rgba(255,255,255,.35); }
    .standing.left { opacity:.45; }
}

.standings.enhanced {
    --standing-line:var(--vs-border,rgba(236,228,255,.16));
    --standing-muted:var(--vs-muted,rgba(235,229,249,.7));
    --standing-font:var(--vs-rodin,'SEGA NewRodin',sans-serif);
    --standing-torus:var(--vs-torus,'Torus',sans-serif);
    margin-top:22px;
    padding:16px 18px 10px;
    border:1px solid var(--standing-line);
    border-radius:16px;
    background:linear-gradient(180deg,#ffffff07,transparent 85px),var(--vs-surface,rgba(10,8,23,.72));
    box-shadow:inset 0 1px #ffffff12,0 6px 20px #06030d26;

    .standings-head,.standing {
        display:grid;
        grid-template-columns:34px minmax(0,1fr) 144px 66px 114px 84px;
        align-items:center;
        column-gap:11px;
    }
    .standings-head { padding-bottom:11px; margin-bottom:3px; border-bottom:1px solid var(--standing-line); }
    .standings-title {
        grid-column:1 / 3;
        display:flex;
        align-items:center;
        gap:11px;
        font:700 18px 'Microsoft YaHei',sans-serif;
        letter-spacing:.08em;
    }
    .standings-title small {
        padding:2px 10px;
        border:1px solid color-mix(in srgb,var(--accent) 45%,transparent);
        border-radius:99px;
        background:color-mix(in srgb,var(--accent) 16%,transparent);
        font-size:12px;
        letter-spacing:.04em;
        color:#efe7ff;
    }
    .col-label { font:700 12px 'Microsoft YaHei',sans-serif; color:var(--standing-muted); text-align:right; white-space:nowrap; }
    .rate-label { grid-column:3 / 5; }
    .standing { min-height:42px; }
    .standing + .standing { border-top:1px solid #ffffff10; }
    .standing.leader { background:linear-gradient(90deg,#ffd75e10,transparent 83%); }
    .standing-place { font:900 19px/1.2 var(--standing-torus); text-align:center; color:var(--standing-muted); }
    .leader .standing-place { text-shadow:0 0 10px var(--vs-gold-glow,rgba(255,201,82,.2)); }
    .standing-name { min-width:0; display:flex; align-items:center; gap:8px; font:700 16px/1.45 'Microsoft YaHei',sans-serif; }
    .standing-name>span { min-width:0; overflow:hidden; text-overflow:ellipsis; white-space:nowrap; }
    .standing-name>span:not(.has-han) { font-family:var(--standing-font); }
    .standing-name small {
        flex:none;
        padding:2px 7px;
        border:1px solid #ffffff24;
        border-radius:99px;
        background:#ffffff0a;
        font-size:11px;
        color:#d2c9dc;
    }
    .rate-track {
        height:8px;
        border-radius:99px;
        background:#ffffff16;
        box-shadow:inset 0 1px 2px #06030d30;
        overflow:hidden;
    }
    .rate-fill {
        height:100%;
        border-radius:inherit;
        background:linear-gradient(90deg,color-mix(in srgb,var(--accent) 62%,transparent),var(--accent));
        box-shadow:inset 0 1px #ffffff30;
    }
    .rate,.record,.rounds {
        font:700 14px/1.3 var(--standing-torus);
        font-kerning:none;
        font-variant-numeric:tabular-nums;
        text-align:right;
        white-space:nowrap;
        color:#e1daec;
    }
    .rate { color:#fff; font-weight:900; font-size:21px; }
    .rate small { margin-left:2px; font-size:12px; color:var(--standing-muted); }
    .rate.empty { color:var(--standing-muted); }
    .record i,.rounds i { margin:0 3px; font-style:normal; color:#ffffff80; }
    .left .standing-place,.left .standing-name>span,.left .rate,.left .record,.left .rounds { color:rgba(255,255,255,.62); }
    .left .rate-track { opacity:.62; }
}
</style>
