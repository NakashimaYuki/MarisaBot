<template>
    <div class="sc-wrap" :class="{ 'is-ap': isAp }">
        <div v-if="isAp" class="ap-rim" aria-hidden="true"></div>
        <div class="sc" :style="{'--lv': level_color}">
            <div class="ambient"><fallback-image :src="covers" fallback="/assets/maimai/cover/0.png" alt=""/></div>
            <div class="veil"></div>
            <div v-if="isAp" class="ap-sheen" aria-hidden="true"></div>

            <div class="head">
                <div class="title">{{ score.title }}</div>
                <span v-if="isTrueBreak" class="score-tag score-tag-tb">
                    <span class="ds" :class="{light: score.level_index === 4}">{{ score.ds.toFixed(1) }}</span>
                    <span class="tb-val" :class="{fallback: score.is_fallback_total_break}">
                        <span class="tb-label">{{ score.is_fallback_total_break ? '绝赞' : '真绝赞' }}</span>
                        <span class="tb-num">{{ trueBreakCount }}{{ score.is_fallback_total_break ? '*' : '' }}</span>
                    </span>
                </span>
                <span v-else class="score-tag">
                    <span class="ds" :class="{light: score.level_index === 4}">{{ score.ds.toFixed(1) }}</span>
                    <span class="ra">{{ score.ra }}</span>
                </span>
            </div>

            <div class="jacket">
                <div class="jacket-img"><fallback-image :src="covers" fallback="/assets/maimai/cover/0.png" alt=""/></div>
                <span class="rank-no">#{{ index }}</span>
                <span v-if="isTrueBreak" class="song-id-tag">{{ score.song_id }}</span>
                <img :src="`/assets/maimai/pic/type_${score.type.toLowerCase()}.png`" class="type-tag" alt="">
            </div>

            <div class="body">
                <div class="ach-row">
                    <span class="ach">
                        <span class="ach-int">{{ Math.floor(score.achievements) }}</span><span class="ach-frac">.{{ score.achievements.toFixed(4).split('.')[1] }}</span><span class="ach-pct">%</span>
                    </span>
                    <img :src="`/assets/maimai/pic/rank_summary_${score.rate}.png`" class="rank" alt="">
                </div>

                <div class="badges">
                    <img :src="`/assets/maimai/pic/icon_${score.fc || 'blank'}.png`" class="icon" alt="">
                    <img :src="`/assets/maimai/pic/icon_${score.fs || 'blank'}.png`" class="icon" alt="">
                    <img v-if="dx_star" :src="`/assets/maimai/pic/music_icon_dxstar_${dx_star}.png`" class="star" alt="">
                    <span v-else class="star star-blank"></span>
                    <span class="dx"><b>{{ score.dxScore }}</b><small>/{{ score.max_dx }}</small></span>
                </div>
            </div>

            <div v-if="isAp" class="ap-glint" aria-hidden="true"></div>
        </div>
    </div>
</template>

<script setup lang="ts">
import {computed} from "vue";
import FallbackImage from "@/components/utils/FallbackImage.vue";
import {maimai_alternativeCover, maimai_levelColors} from "@/GlobalVars";
import {Score as MaiScore} from "@/components/maimai/utils/best_t";
import {dxScoreStar} from "@/components/maimai/utils/ordinal";

const props = defineProps<{ score: MaiScore, index: number, mode?: 'best' | 'true_break' }>()

const level_color = computed(() => maimai_levelColors[props.score.level_index ?? 0])
const covers = computed(() => maimai_alternativeCover(props.score.song_id ?? 0))
const dx_star = computed(() => dxScoreStar(props.score.dxScore, props.score.max_dx))
const isTrueBreak = computed(() => props.mode === 'true_break')
const trueBreakCount = computed(() => props.score.true_break_count ?? props.score.ra ?? 0)
const isAp = computed(() => {
    const fc = props.score.fc?.trim().toLowerCase() ?? ''
    return fc === 'ap' || fc === 'app'
})
</script>

<style scoped>
.sc-wrap {
    position: relative;
    width: 412px;
    height: 180px;
}

.sc {
    --ink: #2b2147;
    --edge: 16px;
    position: relative;
    z-index: 1;
    width: 412px;
    height: 180px;
    border-radius: 24px;
    overflow: hidden;
    isolation: isolate;
    background: #fff;
    box-shadow: 0 0 0 2px rgba(255, 255, 255, 0.9),
                0 14px 30px -14px rgba(84, 36, 110, 0.55);
    color: var(--ink);
}

/* AP / AP+ 统一斜向玻璃扫光（标记 DX 2027 AP+1 达标） */
.sc-wrap.is-ap {
    --ap-outer:
        0 0 0 1px rgba(220, 166, 48, 0.62),
        0 0 7px 0 rgba(242, 192, 72, 0.44),
        0 12px 26px -14px rgba(108, 62, 22, 0.48);
}

:global(.theme-night .sc-wrap.is-ap),
:global(.theme-aurora .sc-wrap.is-ap),
:global(.theme-cyber .sc-wrap.is-ap),
:global(.theme-vapor .sc-wrap.is-ap),
:global(.theme-seigaiha .sc-wrap.is-ap),
:global(.theme-sunset .sc-wrap.is-ap) {
    --ap-outer:
        0 0 0 1px rgba(255, 232, 158, 0.66),
        0 0 8px 0 rgba(255, 222, 130, 0.48),
        0 14px 28px -14px rgba(10, 6, 30, 0.72);
}

.sc-wrap.is-ap .sc {
    box-shadow: var(--ap-outer);
}

.ap-rim {
    position: absolute;
    inset: -0.5px;
    z-index: 2;
    border-radius: 24.5px;
    padding: 1.8px;
    pointer-events: none;
    background: linear-gradient(
        122deg,
        rgba(255, 246, 214, 0.96) 0%,
        rgba(224, 174, 62, 0.94) 38%,
        rgba(255, 253, 242, 1) 58%,
        rgba(214, 158, 44, 0.92) 82%,
        rgba(244, 204, 102, 0.94) 100%
    );
    -webkit-mask: linear-gradient(#fff 0 0) content-box, linear-gradient(#fff 0 0);
    -webkit-mask-composite: xor;
            mask: linear-gradient(#fff 0 0) content-box, linear-gradient(#fff 0 0);
            mask-composite: exclude;
}

.ap-sheen {
    position: absolute;
    inset: 0;
    z-index: 0;
    border-radius: inherit;
    overflow: hidden;
    pointer-events: none;
    background:
        radial-gradient(190px 90px at 63% 0%, rgba(255, 250, 226, 0.34), transparent 72%),
        linear-gradient(
            122deg,
            transparent 27%,
            rgba(242, 192, 74, 0.22) 37%,
            rgba(255, 245, 208, 0.68) 46%,
            rgba(255, 254, 246, 0.94) 50%,
            rgba(255, 242, 198, 0.60) 54%,
            rgba(242, 192, 74, 0.18) 61%,
            transparent 70%
        ),
        linear-gradient(
            122deg,
            rgba(255, 230, 154, 0.12) 0%,
            rgba(250, 214, 118, 0.21) 52%,
            rgba(244, 198, 92, 0.14) 100%
        );
    box-shadow:
        inset 0 0 0 1px rgba(255, 248, 222, 0.78),
        inset 0 1px 7px rgba(252, 222, 136, 0.22);
}

.ap-glint {
    position: absolute;
    left: 24px;
    right: 24px;
    top: 0;
    height: 2px;
    z-index: 4;
    border-radius: 999px;
    pointer-events: none;
    background: linear-gradient(
        90deg,
        transparent 0%,
        rgba(255, 244, 204, 0.44) 44%,
        rgba(255, 254, 246, 0.98) 63%,
        rgba(255, 242, 196, 0.50) 78%,
        transparent 96%
    );
}

.ambient {
    position: absolute;
    inset: -40px;
    filter: blur(26px) saturate(1.6);
    opacity: 0.55;
    z-index: -2;
}

.veil {
    position: absolute;
    inset: 0;
    z-index: -1;
    background: linear-gradient(90deg, rgba(255, 255, 255, 0.35) 0%, rgba(255, 255, 255, 0.72) 40%, rgba(255, 255, 255, 0.8) 100%);
    box-shadow: inset 0 1.5px 0 rgba(255, 255, 255, 0.95);
    border-radius: inherit;
}

.head {
    position: absolute;
    left: 18px;
    right: var(--edge);
    top: 7px;
    height: 44px;
    z-index: 2;
    display: flex;
    align-items: center;
    gap: 10px;
}

.title {
    flex: 1;
    min-width: 0;
    font-family: 'SEGA NewRodin', 'Microsoft YaHei', sans-serif;
    font-weight: 900;
    font-size: 34px;
    line-height: 1.2;
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
    padding-block: 4px 0.2em;
    margin-block: -4px -0.2em;
}

/* 定数（难度色）+ RA（墨色）合成一枚双色胶囊。 */
.score-tag {
    flex-shrink: 0;
    display: flex;
    align-items: stretch;
    border-radius: 9999px;
    overflow: hidden;
    font: bold 21px/1.15 'Torus', sans-serif;
    letter-spacing: -0.02em;
    box-shadow: 0 3px 8px -2px color-mix(in srgb, var(--lv) 70%, transparent);
}

.ds {
    padding: 2px 6px 1px 9px;
    background: var(--lv);
    color: #fff;
    text-shadow: 0 1px 2px rgba(0, 0, 0, 0.25);
    display: inline-flex;
    align-items: center;
}

.ds.light {
    color: #5b2a86;
    text-shadow: none;
}

.ra {
    padding: 2px 9px 1px 6px;
    background: var(--ink);
    color: #fff;
}

/* 真绝赞50 模式：高亮真绝赞数字槽位 */
.score-tag-tb {
    box-shadow: 0 3px 10px -2px rgba(92, 30, 110, 0.55);
}

.tb-val {
    display: inline-flex;
    align-items: baseline;
    gap: 4px;
    padding: 2px 10px 1px 8px;
    background: linear-gradient(135deg, #2b1d52 0%, #631f78 100%);
    color: #ffd95e;
}

.tb-val.fallback {
    background: linear-gradient(135deg, #3c425e 0%, #525878 100%);
    color: #ffe394;
}

.tb-label {
    font-family: 'Microsoft YaHei', 'Resource Han Rounded', sans-serif;
    font-weight: 900;
    font-size: 15px;
    line-height: 1;
    color: #ffffff;
    letter-spacing: 0.02em;
}

.tb-num {
    font-family: 'Torus', sans-serif;
    font-weight: 800;
    font-size: 22px;
    line-height: 1.05;
    font-variant-numeric: tabular-nums;
}

.jacket {
    position: absolute;
    left: 14px;
    top: 62px;
    width: 104px;
    height: 104px;
    z-index: 2;
    border-radius: 14px;
    box-shadow: 0 0 0 3px var(--lv), 0 8px 18px -6px rgba(0, 0, 0, 0.45);
}

.jacket-img {
    width: 100%;
    height: 100%;
    border-radius: 14px;
    overflow: hidden;
}

.ambient :deep(img),
.jacket-img :deep(img) {
    width: 100%;
    height: 100%;
    object-fit: cover;
}

.rank-no {
    position: absolute;
    left: -3px;
    top: -3px;
    min-width: 42px;
    padding: 2px 7px 1px 6px;
    border-radius: 14px 0 12px 0;
    background: var(--lv);
    color: #fff;
    font: bold 17px/1.1 'Torus', sans-serif;
    text-align: center;
    text-shadow: 0 1px 2px rgba(0, 0, 0, 0.3);
}

.song-id-tag {
    position: absolute;
    right: -3px;
    top: -3px;
    padding: 2px 6px;
    border-radius: 0 14px 0 10px;
    background: rgba(24, 17, 50, 0.9);
    color: #f4f7ff;
    font: bold 14px/1.15 'Torus', sans-serif;
    letter-spacing: -0.02em;
    box-shadow: 0 1px 4px rgba(0, 0, 0, 0.3);
}

.type-tag {
    position: absolute;
    left: 5px;
    bottom: 5px;
    height: 19px;
    filter: drop-shadow(0 2px 3px rgba(0, 0, 0, 0.45));
}

.body {
    position: absolute;
    left: 132px;
    right: var(--edge);
    top: 60px;
    bottom: 12px;
    z-index: 2;
    display: flex;
    flex-direction: column;
    justify-content: space-between;
}

.ach-row {
    display: flex;
    align-items: baseline;
    justify-content: space-between;
    gap: 6px;
}

.ach {
    font-family: 'Torus', sans-serif;
    font-weight: bold;
    line-height: 1;
    white-space: nowrap;
    letter-spacing: -0.02em;
}

.ach-int {
    font-size: 50px;
}

.ach-frac {
    font-size: 36px;
}

.ach-pct {
    font-size: 22px;
    margin-left: 1px;
    opacity: 0.6;
}

/* 评级图标无透明边距，底边落在基线上即与整数大字（字高约 32px）大致居中。 */
.rank {
    height: 29px;
}

.badges {
    display: flex;
    align-items: center;
    gap: 8px;
    height: 44px;
}

.badges .icon {
    height: 42px;
    filter: drop-shadow(0 1px 2px rgba(0, 0, 0, 0.3));
}

.dx {
    display: flex;
    align-items: center;
    font: bold 27px/1 'Torus', sans-serif;
    white-space: nowrap;
}

.dx small {
    font-size: 21px;
    opacity: 0.55;
}

.star {
    width: 42px;
    height: 42px;
    object-fit: contain;
}

/* 无星时用星形剪影占位，配色同 icon_blank（浅灰底 + 深一档描边）；剪影取 5 星图，1–4 星图右下两角被画布截平。 */
.star-blank {
    position: relative;
    background: #d4d5da;
    -webkit-mask: url(/assets/maimai/pic/music_icon_dxstar_5.png) center / contain no-repeat;
            mask: url(/assets/maimai/pic/music_icon_dxstar_5.png) center / contain no-repeat;
}

.star-blank::after {
    content: '';
    position: absolute;
    inset: 1.5px;
    background: #e9eaed;
    -webkit-mask: inherit;
            mask: inherit;
}
</style>
