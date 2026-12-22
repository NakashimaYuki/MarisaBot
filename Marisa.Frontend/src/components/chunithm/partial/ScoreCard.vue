<script setup lang="ts">
import {Score as ChuScore} from "@/components/chunithm/utils/best_t";
import FallbackImage from "@/components/utils/FallbackImage.vue";
import {computed, ref} from "vue";
import {chunithm_levelColors} from "@/GlobalVars";
import {GetContrastingTextColor, MakeRgba} from "@/utils/color";
import {ToFixedNoRound} from "@/utils/str";
import {ACHIEVEMENT_MAX, chainOfFc, getRank, normalizeCombo, rankIcon} from "@/components/chunithm/utils/score";
import ScoreMarks from "@/components/chunithm/partial/ScoreMarks.vue";

const props = defineProps<{ score: ChuScore; index?: number }>();

const numericScore = computed(() => {
    const v = Number(props.score.score);
    return Number.isFinite(v) ? v : 0;
});

// b30/b50 卡片拿到的是原始 fc，借 chu vs 的 versus_* 素材族渲染官方标记；
// 满分（>= 1,010,000）统一映射为 alljusticecritical，确保渲染官方 AJC 图标而非普通 AJ。
const combo = computed(() =>
    numericScore.value >= ACHIEVEMENT_MAX
        ? "alljusticecritical"
        : normalizeCombo(props.score.fc)
);
const chain = computed(() => chainOfFc(props.score.full_chain || props.score.fc));
const hasAnyMark = computed(() => Boolean(combo.value || chain.value));
const hasTwoMarks = computed(() => Boolean(combo.value && chain.value));

const rankSlug = computed(() => {
    const raw = (props.score.Rank || props.score.rank || "").trim().toLowerCase();
    return raw || getRank(numericScore.value);
});

const formattedDs = computed(() => {
    const ds = Number(props.score.ds);
    return Number.isFinite(ds) ? ToFixedNoRound(ds, 1) : "0.0";
});

const formattedRa = computed(() => {
    const ra = Number(props.score.ra);
    return Number.isFinite(ra) ? ToFixedNoRound(ra, 2) : "0.00";
});

const formattedScore = computed(() =>
    Math.max(0, Math.round(numericScore.value))
        .toString()
        .padStart(7, "0")
        .replace(/\B(?=(\d{4})+(?!\d))/g, ",")
);

const imgEl = ref<typeof FallbackImage | null>(null);

const img_color = ref({r: 36, g: 36, b: 44});
const bg_color = computed(() =>
    `linear-gradient(to right, ${MakeRgba(img_color.value, 1)} 50%, ${MakeRgba(img_color.value, 0)})`
);

const text_color = computed(() => GetContrastingTextColor(img_color.value));

const level_color = computed(() => chunithm_levelColors[props.score.level_index ?? 0] ?? chunithm_levelColors[3]);

function UpdateColor() {
    const avg = imgEl.value?.GetAverageRGB(0, 0, 12, 200);
    if (avg && Number.isFinite(avg.r) && Number.isFinite(avg.g) && Number.isFinite(avg.b)) {
        img_color.value = avg;
    }
}
</script>

<template>
    <div class="w-[400px] h-[200px] relative">
        <fallback-image
            ref="imgEl"
            @load="UpdateColor"
            :src="[`${props.score.mid}.png`]"
            fallback="0.png"
            :prefix="'/assets/chunithm/cover/'"
            class="inline w-1/2 h-full rounded-r-3xl absolute left-1/2 object-cover"
        />
        <div class="absolute w-full h-full rounded-l-3xl" :style="['background-image:' + bg_color]">
            <div class="font-osu-web mt-4 ml-5 relative flex flex-col gap-[2px]" :style="['color:' + text_color]">
                <div class="flex items-center gap-3">
                    <div
                        class="text-3xl flex w-fit justify-center items-center"
                        :style="`background-color: ${level_color}`"
                    >
                        <div class="text-center bg-gray-400 text-black font-bold w-[75px] m-[1.5px] px-[5px]">
                            {{ formattedDs }}
                        </div>
                        <div class="text-center w-[75px] text-white pl-[2.5px] px-[5px] font-bold">
                            {{ formattedRa }}
                        </div>
                    </div>
                    <span v-if="index != null" class="rank-index">#{{ index }}</span>
                </div>
                <!-- title -->
                <div class="tracking-wider pb-2 text-4xl w-[364px] whitespace-nowrap overflow-hidden overflow-ellipsis">
                    {{ score.title }}
                </div>
                <!-- scores -->
                <div class="tracking-wide flex items-end -mt-4">
                    <span class="text-6xl font-bold">
                        {{ formattedScore }}
                    </span>
                </div>
                <!-- footer -->
                <div class="h-fit flex gap-2 items-center mt-1">
                    <span v-if="hasAnyMark" class="card-marks" :class="{ 'has-two-marks': hasTwoMarks }">
                        <ScoreMarks family="common" :combo="combo" :chain="chain"/>
                    </span>
                    <img :src="rankIcon(rankSlug)" alt="" class="h-[30px] shrink-0">
                </div>
            </div>
        </div>
    </div>
</template>

<style scoped lang="postcss">
/* 单标记保持 155px 对齐右侧 30px 评级图标；同时存在 combo + chain 时缩至 118px 左对齐，避免向左溢出或与评级重叠 */
.card-marks {
    --chu-mark-width: 155px;
    width: auto;
    display: inline-flex;
    align-items: center;
    flex-shrink: 0;
}

.card-marks.has-two-marks {
    --chu-mark-width: 118px;
}

.card-marks :deep(.chu-marks) {
    width: auto;
    justify-content: flex-start;
    gap: 6px;
}

.rank-index {
    font-size: 26px;
    font-weight: 800;
    line-height: 1;
    opacity: 0.82;
    font-variant-numeric: tabular-nums;
}
</style>
