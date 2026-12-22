<template>
    <article class="ys-poster" :class="{ 'is-interactive': interactive }">
        <!-- Band 1: Luminous DX2026 Artwork Hero melting seamlessly into light paper -->
        <header
            class="ys-hero"
            :class="{ 'is-active': interactive && activeSection === 'profile' }"
            @click="onSelect('profile')"
        >
            <div class="ys-hero-art">
                <fallback-image :key="draft.heroFrameId" :src="heroFrameSources" fallback="/assets/maimai/pic/mai_splash.png" alt=""/>
                <div class="ys-hero-veil"></div>
            </div>

            <img src="/assets/maimai/pic/logo_2026.png" alt="舞萌DX 2026" class="ys-hero-logo"/>

            <div class="ys-hero-deck">
                <div class="ys-hero-masthead">
                    <div class="ys-title-group">
                        <h1 class="ys-title">2026 版本总结</h1>
                        <span class="ys-title-period ys-num">2026.06.11 – 2026.12.11</span>
                    </div>
                </div>

                <div class="ys-hero-divider"></div>

                <div class="ys-hero-bottom">
                    <div class="ys-identity">
                        <div class="ys-avatar">
                            <fallback-image v-if="iconSources.length" :key="`icon-${draft.player.iconId}`" :src="iconSources" fallback="" alt=""/>
                            <div v-else class="ys-avatar-monogram">{{ playerMonogram }}</div>
                        </div>

                        <div class="ys-identity-meta">
                            <div class="ys-nickname" :class="{ 'is-long': displayNickname.length > 14 }">
                                {{ displayNickname }}
                            </div>
                            <div v-if="draft.player.trophyName || danBadge" class="ys-identity-badges">
                                <mai-trophy-plate
                                    v-if="draft.player.trophyName"
                                    :name="draft.player.trophyName"
                                    :color="draft.player.trophyColor"
                                    size="poster"
                                />
                                <img v-if="danBadge" :src="danBadge" alt="" class="ys-dan-badge"/>
                            </div>
                        </div>
                    </div>

                    <div v-if="heroRatingVal != null || namePlateSources.length" class="ys-hero-right">
                        <mai-dx-rating-plate v-if="heroRatingVal != null" :rating="heroRatingVal" :width="256"/>
                        <div v-if="namePlateSources.length" class="ys-equipped-plate">
                            <fallback-image :key="`plate-${draft.player.namePlateId}`" :src="namePlateSources" fallback="" alt=""/>
                        </div>
                    </div>
                </div>
            </div>
        </header>

        <!-- Band 2: Version Chronicle (Paper-Flat Adaptive KPI + Trend) -->
        <section
            v-if="hasChronicleData"
            class="ys-section ys-chronicle"
            :class="{ 'is-active': interactive && activeSection === 'timeline' }"
            @click="onSelect('timeline')"
        >
            <div class="ys-sec-head">
                <h2 class="ys-sec-title">版本历程</h2>
                <span class="ys-sec-caption">半年度游玩与 Rating 轨迹</span>
            </div>

            <div class="ys-kpi-strip" :class="kpiStripClass">
                <!-- Rating Trajectory (Start -> End) -->
                <div v-if="startRatingVal != null && endRatingVal != null" class="ys-kpi-cell ys-kpi-trajectory">
                    <div class="ys-kpi-meta ys-num">
                        <span>版本初{{ draft.timeline.startRatingDate ? ` ${draft.timeline.startRatingDate}` : '' }}</span>
                        <span class="ys-meta-sep">→</span>
                        <span>版本末{{ draft.timeline.endRatingDate ? ` ${draft.timeline.endRatingDate}` : '' }}</span>
                    </div>
                    <div class="ys-ra-flow ys-num">
                        <span class="ys-ra-start">{{ startRatingVal }}</span>
                        <span class="ys-ra-arrow">→</span>
                        <span class="ys-ra-end">{{ endRatingVal }}</span>
                    </div>
                    <div class="ys-tier-bar" :style="{ background: ratingTierGradient(endRatingVal) }"></div>
                </div>

                <!-- Start-only fallback if endRating absent -->
                <div v-else-if="startRatingVal != null" class="ys-kpi-cell ys-kpi-trajectory">
                    <div class="ys-kpi-meta ys-num">
                        <span>版本初 Rating{{ draft.timeline.startRatingDate ? ` · ${draft.timeline.startRatingDate}` : '' }}</span>
                    </div>
                    <div class="ys-ra-flow ys-num">
                        <span class="ys-ra-end">{{ startRatingVal }}</span>
                    </div>
                    <div class="ys-tier-bar" :style="{ background: ratingTierGradient(startRatingVal) }"></div>
                </div>

                <!-- Rating Delta -->
                <div v-if="ratingDelta != null" class="ys-kpi-cell ys-kpi-delta">
                    <div
                        class="ys-hook-num ys-num"
                        :class="[deltaToneClass, { 'is-compact': ratingDeltaText.length >= 5 }]"
                    >{{ ratingDeltaText }}</div>
                    <div class="ys-kpi-label">版本 Rating 涨幅</div>
                </div>

                <!-- Play Count -->
                <div v-if="hasPlayCount" class="ys-kpi-cell ys-kpi-plays">
                    <div class="ys-hook-num-row ys-num">
                        <span
                            class="ys-hook-num"
                            :class="{ 'is-compact': (draft.timeline.playCount ?? 0) >= 10000 }"
                        >{{ draft.timeline.playCount }}</span>
                        <span class="ys-hook-unit">次</span>
                    </div>
                    <div class="ys-kpi-label ys-num">版本游玩 · 月均 {{ monthlyPlayAvg }}</div>
                </div>

                <!-- Monthly Avg companion cell when ONLY playCount exists -->
                <div v-if="hasPlayCount && startRatingVal == null" class="ys-kpi-cell ys-kpi-monthly">
                    <div class="ys-hook-num-row ys-num">
                        <span class="ys-hook-num is-compact">{{ monthlyPlayAvg }}</span>
                        <span class="ys-hook-unit">次/月</span>
                    </div>
                    <div class="ys-kpi-label">统计周期 6 个月</div>
                </div>
            </div>

            <!-- Full-Width Rating Trend Curve -->
            <div v-if="trendChart" class="ys-trend-wrap">
                <svg class="ys-trend-svg" :viewBox="`0 0 ${trendChart.w} ${trendChart.h}`" preserveAspectRatio="none">
                    <defs>
                        <linearGradient id="ysTrendStroke" x1="0%" y1="0%" x2="100%" y2="0%">
                            <stop offset="0%" stop-color="#1E5CE6"/>
                            <stop offset="60%" stop-color="#5B5CE6"/>
                            <stop offset="100%" stop-color="#D9386A"/>
                        </linearGradient>
                        <linearGradient id="ysTrendArea" x1="0%" y1="0%" x2="0%" y2="100%">
                            <stop offset="0%" stop-color="#1E5CE6" stop-opacity="0.16"/>
                            <stop offset="100%" stop-color="#1E5CE6" stop-opacity="0"/>
                        </linearGradient>
                    </defs>
                    <line
                        v-for="y in trendChart.gridY"
                        :key="y"
                        x1="12"
                        :x2="trendChart.w - 12"
                        :y1="y"
                        :y2="y"
                        stroke="rgba(17, 22, 41, 0.08)"
                        stroke-dasharray="4 6"
                    />
                    <path :d="trendChart.areaPath" fill="url(#ysTrendArea)"/>
                    <path :d="trendChart.linePath" fill="none" stroke="url(#ysTrendStroke)" stroke-width="3" stroke-linecap="round" stroke-linejoin="round"/>
                    <circle :cx="trendChart.first.x" :cy="trendChart.first.y" r="5" fill="#1E5CE6" stroke="#F7F8FC" stroke-width="2.5"/>
                    <circle :cx="trendChart.last.x" :cy="trendChart.last.y" r="5.5" fill="#D9386A" stroke="#F7F8FC" stroke-width="2.5"/>
                </svg>
                <div class="ys-trend-footer ys-num">
                    <span>起始 {{ trendChart.minVal }}</span>
                    <span>落雪 Rating 历史走势</span>
                    <span>峰值 {{ trendChart.maxVal }}</span>
                </div>
            </div>

            <div v-else-if="startRatingVal != null && endRatingVal != null" class="ys-spectrum-wrap">
                <div class="ys-spectrum-bar">
                    <div
                        v-if="spectrumMarkers.startPct !== null"
                        class="ys-spectrum-pin is-start"
                        :style="{ left: `${spectrumMarkers.startPct}%` }"
                    ></div>
                    <div
                        v-if="spectrumMarkers.endPct !== null"
                        class="ys-spectrum-pin is-end"
                        :style="{ left: `${spectrumMarkers.endPct}%` }"
                    ></div>
                </div>
                <div class="ys-spectrum-ticks ys-num">
                    <span>10000</span>
                    <span>12000</span>
                    <span>13000</span>
                    <span>14000</span>
                    <span>15000</span>
                    <span>16000+</span>
                </div>
            </div>
        </section>

        <section
            v-else-if="interactive"
            class="ys-section-omitted"
            :class="{ 'is-active': activeSection === 'timeline' }"
            @click="onSelect('timeline')"
        >
            <span>版本历程：暂未填写游玩次数或起始 Rating（导出图片时将自动隐藏，点击编辑）</span>
        </section>

        <!-- Band 3: Highlight Tracks (Paper-Flat, 1/2/3/4 Adaptive Grid, Zero Nested Cards) -->
        <section
            v-if="visibleHighlightSlots.length > 0"
            class="ys-section ys-highlights"
            :class="{ 'is-active': interactive && activeSection === 'highlights' }"
            @click="onSelect('highlights')"
        >
            <div class="ys-sec-head">
                <h2 class="ys-sec-title">含金量代表曲</h2>
                <span v-if="interactive && filledHighlightCount === 3" class="ys-sec-caption is-accent">
                    已选 3 首 · 导出时第 1 首将自动升格为通栏主代表曲
                </span>
                <span v-else class="ys-sec-caption">本版本最值得铭记的乐曲</span>
            </div>

            <div class="ys-highlight-grid" :class="highlightGridClass">
                <div
                    v-for="(slot, pos) in visibleHighlightSlots"
                    :key="slot.index"
                    class="ys-track-entry"
                    :class="{
                        'is-clickable': interactive,
                        'is-spotlight': isSpotlightSlot(pos),
                        'is-empty-slot': !slot.song,
                    }"
                    :style="slot.song ? { '--diff': diffColor(slot.song.levelIndex) } : undefined"
                    @click.stop="onSelectHighlight(slot.index)"
                >
                    <template v-if="slot.song">
                        <!-- Layer 1: Optional Custom Tag (Full cell width, never collides with constant/RA) -->
                        <div v-if="slot.song.tag" class="ys-track-tag">{{ slot.song.tag }}</div>

                        <!-- Layer 2: Exact-aligned 124px (or 152px spotlight) Jacket + Title & Achievement -->
                        <div class="ys-track-media">
                            <div class="ys-track-jacket">
                                <div class="ys-jacket-img">
                                    <fallback-image :key="`hl-${slot.song.songId}`" :src="maimai_alternativeCover(slot.song.songId)" fallback="/assets/maimai/cover/0.png" alt=""/>
                                </div>
                                <img :src="`/assets/maimai/pic/type_${slot.song.type.toLowerCase()}.png`" class="ys-type-mark" alt=""/>
                            </div>

                            <div class="ys-track-core">
                                <div class="ys-track-title" :class="{ 'is-zh': hasSimplifiedChinese(slot.song.title) }">
                                    {{ slot.song.title }}
                                </div>

                                <div class="ys-track-ach-row">
                                    <div class="ys-ach ys-arcade-num">
                                        <span class="ys-ach-int">{{ Math.floor(slot.song.achievement) }}</span><span class="ys-ach-frac">.{{ slot.song.achievement.toFixed(4).split('.')[1] }}%</span>
                                    </div>
                                    <img
                                        :src="`/assets/maimai/pic/rank_summary_${(slot.song.rank || calcRank(slot.song.achievement)).toLowerCase()}.png`"
                                        class="ys-rank-img"
                                        alt=""
                                    />
                                </div>
                            </div>
                        </div>

                        <!-- Layer 3: Full-Width 478px Telemetry Footer (No icon_blank.png, zero wrap collision) -->
                        <div class="ys-track-footer">
                            <div class="ys-track-telemetry ys-num">
                                <span class="ys-diff-tag">
                                    <i class="ys-diff-pip"></i>{{ diffShortZh(slot.song.levelIndex) }} {{ slot.song.constant.toFixed(1) }}
                                </span>
                                <span class="ys-ra-val">RA {{ slot.song.rating }}</span>
                                <span v-if="slot.song.maxDx > 0" class="ys-dx-val">{{ slot.song.dxScore }}/{{ slot.song.maxDx }}</span>
                                <span v-else-if="slot.song.dxScore > 0" class="ys-dx-val">DX {{ slot.song.dxScore }}</span>
                                <span v-if="slot.song.playCount" class="ys-pc-val">PC {{ slot.song.playCount }}</span>
                            </div>

                            <div v-if="slot.song.fc || slot.song.fs || slotDxStar(slot.song) > 0" class="ys-track-badges">
                                <img v-if="slot.song.fc" :src="`/assets/maimai/pic/icon_${slot.song.fc}.png`" class="ys-badge-icon" alt=""/>
                                <img v-if="slot.song.fs" :src="`/assets/maimai/pic/icon_${slot.song.fs}.png`" class="ys-badge-icon" alt=""/>
                                <img
                                    v-if="slotDxStar(slot.song) > 0"
                                    :src="`/assets/maimai/pic/music_icon_dxstar_${slotDxStar(slot.song)}.png`"
                                    class="ys-dx-star"
                                    alt=""
                                />
                            </div>
                        </div>
                    </template>

                    <template v-else>
                        <div class="ys-track-empty">
                            <span class="ys-empty-plus">+</span>
                            <span>选择第 {{ slot.index + 1 }} 首含金量代表曲</span>
                        </div>
                    </template>
                </div>
            </div>
        </section>

        <!-- Band 4: Pure Matte Obsidian Gallery — 2026 Achieved Plates -->
        <section
            v-if="achievedPlateItems.length > 0"
            class="ys-gallery-band"
            :class="{ 'is-active': interactive && activeSection === 'plates', 'is-dense': achievedPlateItems.length > 10 }"
            @click="onSelect('plates')"
        >
            <div class="ys-gallery-inner">
                <div class="ys-sec-head is-dark">
                    <h2 class="ys-sec-title">2026 取得牌子</h2>
                    <div v-if="draft.plateTotals" class="ys-plate-ledger ys-num">
                        <span><em>极</em> {{ draft.plateTotals.kiwami }}/{{ draft.plateTotals.kiwamiTotal }}</span>
                        <span><em>将</em> {{ draft.plateTotals.shou }}/{{ draft.plateTotals.shouTotal }}</span>
                        <span><em>神</em> {{ draft.plateTotals.kami }}/{{ draft.plateTotals.kamiTotal }}</span>
                        <span><em>舞舞</em> {{ draft.plateTotals.maimai }}/{{ draft.plateTotals.maimaiTotal }}</span>
                    </div>
                </div>

                <div class="ys-plate-grid" :style="plateGridStyle">
                    <div v-for="plate in achievedPlateItems" :key="plate.key" class="ys-plate-item">
                        <div class="ys-plate-frame">
                            <img v-if="plate.image" :src="plate.image" :alt="plate.key" class="ys-plate-img"/>
                            <div v-else class="ys-plate-fallback">{{ plate.key }}</div>
                        </div>
                        <div class="ys-plate-name">{{ plate.key }}</div>
                    </div>
                </div>
            </div>
        </section>

        <section
            v-else-if="interactive"
            class="ys-section-omitted"
            :class="{ 'is-active': activeSection === 'plates' }"
            @click="onSelect('plates')"
        >
            <span>2026 取得牌子：无（导出图片时将自动隐藏此板块，点击可勾选）</span>
        </section>

        <!-- Band 5: Next Version Wishlist (DX2027 CiRCLE — Wide 2-Col + Full-Width Message) -->
        <section
            v-if="hasWishlistContent"
            class="ys-section ys-wishlist"
            :class="{ 'is-active': interactive && activeSection === 'wishlist' }"
            @click="onSelect('wishlist')"
        >
            <div class="ys-sec-head">
                <h2 class="ys-sec-title">下版本展望</h2>
                <span class="ys-sec-caption is-accent">舞萌DX 2027 · CiRCLE</span>
            </div>

            <!-- 5A: Wishlist Songs & Areas (Wide 2-col 476px each, or full-width 3-col if only one filled) -->
            <div v-if="hasRow5A" class="ys-wish-row-a" :class="{ 'is-single': !(hasWishSongs && hasWishAreas) }">
                <div v-if="hasWishSongs" class="ys-wish-block">
                    <h3 class="ys-wish-subhead">想玩的乐曲</h3>
                    <div class="ys-wish-list" :class="{ 'is-horizontal': !hasWishAreas }">
                        <div v-for="(song, i) in draft.wishlist.songs" :key="`${song.songId}-${i}`" class="ys-wish-song">
                            <div class="ys-wish-cover">
                                <fallback-image :key="`ws-${song.songId}-${i}`" :src="wishlistCoverSources(song)" fallback="/assets/maimai/cover/0.png" alt=""/>
                            </div>
                            <div class="ys-wish-song-meta">
                                <div class="ys-wish-item-title">{{ song.title }}</div>
                                <div class="ys-wish-item-sub ys-num">
                                    <span class="ys-diff-dot" :style="{ background: diffColor(song.levelIndex) }"></span>
                                    <span>{{ diffZh(song.levelIndex) }} {{ song.level || (song.constant > 0 ? song.constant.toFixed(1) : '') }}</span>
                                    <span class="ys-sub-sep">·</span>
                                    <span class="ys-sub-tag">{{ song.type }}</span>
                                </div>
                            </div>
                        </div>
                    </div>
                </div>

                <div v-if="hasWishAreas" class="ys-wish-block">
                    <h3 class="ys-wish-subhead">想玩的区域</h3>
                    <div class="ys-wish-list" :class="{ 'is-horizontal': !hasWishSongs }">
                        <div v-for="(area, i) in draft.wishlist.areas" :key="`${area.id}-${i}`" class="ys-wish-area">
                            <div class="ys-area-ring" :class="{ 'has-icon': Boolean(area.iconUrl) }">
                                <fallback-image v-if="area.iconUrl" :key="`wa-${area.id}-${i}`" :src="[area.iconUrl]" fallback="" alt=""/>
                                <span v-else class="ys-area-glyph">{{ areaGlyph(area.name) }}</span>
                            </div>
                            <div class="ys-wish-area-meta">
                                <div class="ys-wish-item-title">{{ area.name }}</div>
                                <div v-if="area.jpName" class="ys-wish-item-sub">{{ area.jpName }}</div>
                            </div>
                        </div>
                    </div>
                </div>
            </div>

            <!-- 5B: Targets & Collections (align-items: start; collapses empty side cleanly) -->
            <div
                v-if="hasRow5B"
                class="ys-wish-row-b"
                :class="{
                    'is-single': !(hasWishTarget && hasAnyCollection),
                    'has-top-rule': hasRow5A,
                }"
            >
                <div v-if="hasWishTarget" class="ys-target-panel">
                    <div v-if="targetRatingVal != null" class="ys-target-rating-block">
                        <h3 class="ys-wish-subhead">下版本目标 Rating</h3>
                        <div class="ys-target-ra-main ys-num">
                            <span class="ys-target-ra-num">{{ targetRatingVal }}</span>
                            <span v-if="targetDeltaLabel" class="ys-target-gap-pill">{{ targetDeltaLabel }}</span>
                        </div>
                        <div class="ys-tier-bar is-target" :style="{ background: ratingTierGradient(targetRatingVal) }"></div>
                        <div v-if="currentDisplayRating" class="ys-target-current ys-num">
                            当前 Rating {{ currentDisplayRating }}
                        </div>
                    </div>

                    <div v-if="targetPlateItems.length > 0" class="ys-target-plates-block">
                        <h3 class="ys-wish-subhead">想取得的牌子</h3>
                        <div class="ys-target-plates-row" :style="targetPlateGridStyle">
                            <div v-for="plate in targetPlateItems" :key="plate.key" class="ys-target-plate">
                                <div class="ys-target-plate-frame">
                                    <img v-if="plate.image" :src="plate.image" :alt="plate.key" class="ys-target-plate-img"/>
                                    <div v-else class="ys-plate-fallback is-light">{{ plate.key }}</div>
                                </div>
                                <span class="ys-target-plate-name">{{ plate.key }}</span>
                            </div>
                        </div>
                    </div>
                </div>

                <!-- Flat Matte Tint Tray for Collections (No nested card shadows) -->
                <div v-if="hasAnyCollection" class="ys-collection-tray">
                    <h3 class="ys-wish-subhead">想取得的收藏品</h3>
                    <div class="ys-wish-collections">
                        <div v-if="draft.wishlist.trophy" class="ys-col-entry">
                            <mai-trophy-plate
                                :name="draft.wishlist.trophy.name"
                                :color="draft.wishlist.trophy.color"
                                size="poster"
                                block
                            />
                        </div>

                        <div v-if="draft.wishlist.frame" class="ys-col-entry">
                            <div class="ys-col-frame-preview">
                                <fallback-image :key="`wf-${draft.wishlist.frame.id}`" :src="assetSources('frame', draft.wishlist.frame)" fallback="" alt=""/>
                            </div>
                            <div class="ys-col-caption">
                                <span>{{ draft.wishlist.frame.name }}</span>
                                <small>背景</small>
                            </div>
                        </div>

                        <div v-if="draft.wishlist.icon" class="ys-col-icon-row">
                            <div class="ys-col-icon-preview">
                                <fallback-image :key="`wi-${draft.wishlist.icon.id}`" :src="assetSources('icon', draft.wishlist.icon)" fallback="" alt=""/>
                            </div>
                            <div class="ys-col-icon-text">
                                <div class="ys-col-icon-name">{{ draft.wishlist.icon.name }}</div>
                                <div class="ys-col-icon-kind">头像</div>
                            </div>
                        </div>
                    </div>
                </div>
            </div>

            <!-- 5C: Full-Width Editorial Message (Never stretches a sibling column!) -->
            <div v-if="hasWishMessage" class="ys-letter-band" :class="{ 'has-top-gap': hasRow5A || hasRow5B }">
                <p class="ys-note-text" :class="{ 'is-long': trimmedMessage.length > 140 }">{{ trimmedMessage }}</p>
                <div class="ys-letter-sign">— {{ displayNickname }}</div>
            </div>

            <!-- Interactive partial-fill helper bar -->
            <div v-if="interactive && missingWishlistCount > 0" class="ys-wish-partial-hint">
                还有 {{ missingWishlistCount }} 项选填未填（导出时自动隐藏）· 点击继续补充
            </div>
        </section>

        <section
            v-else-if="interactive"
            class="ys-section-omitted"
            :class="{ 'is-active': activeSection === 'wishlist' }"
            @click="onSelect('wishlist')"
        >
            <span>下版本心愿单：暂未填写（导出图片时将自动隐藏，点击可挑选 CiRCLE 心愿曲/区域/目标）</span>
        </section>

        <!-- Band 6: Deep Obsidian Brand Footer -->
        <footer class="ys-footer">
            <div class="ys-footer-brand">
                <svg class="ys-footer-ring" viewBox="0 0 28 28" fill="none" aria-hidden="true">
                    <circle cx="14" cy="14" r="11" stroke="#5EE7FF" stroke-width="2" stroke-dasharray="6.5 2.15"/>
                    <circle cx="14" cy="14" r="3.5" fill="#5EE7FF"/>
                </svg>
                <span>舞萌DX 2026 版本总结</span>
            </div>
            <span class="ys-footer-meta ys-num">MarisaBot · DX2026 → CiRCLE</span>
        </footer>
    </article>
</template>

<script setup lang="ts">
import {computed} from 'vue'
import FallbackImage from '@/components/utils/FallbackImage.vue'
import MaiDxRatingPlate from '@/components/maimai/partial/MaiDxRatingPlate.vue'
import MaiTrophyPlate from '@/components/maimai/partial/MaiTrophyPlate.vue'
import {maimai_alternativeCover} from '@/GlobalVars'
import {dxScoreStar} from '@/components/maimai/utils/ordinal'
import {
    calcRank,
    danBadgePath,
    DEFAULT_HERO_FRAME_ID,
    DIFF_COLORS,
    DIFF_NAMES_ZH,
    EditorSectionKey,
    lxnsAssetSources,
    resolvePlateImage,
    YEAR_SUMMARY_MONTHS,
    YearSummaryDraft,
    YearSummaryHighlightSong,
    YearSummaryPlateCatalogItem,
    YearSummaryWishlistAsset,
    YearSummaryWishlistSong,
} from '@/components/maimai/utils/year_summary_t'

const DIFF_SHORT_ZH = ['绿', '黄', '红', '紫', '白'] as const

const props = withDefaults(defineProps<{
    draft: YearSummaryDraft
    allPlates?: YearSummaryPlateCatalogItem[]
    interactive?: boolean
    activeSection?: EditorSectionKey | null
}>(), {
    allPlates: () => [],
    interactive: false,
    activeSection: null,
})

const emit = defineEmits<{
    (e: 'select-section', section: EditorSectionKey): void
    (e: 'select-highlight-slot', index: number): void
}>()

const heroFrameSources = computed(() => lxnsAssetSources('frame', props.draft.heroFrameId || DEFAULT_HERO_FRAME_ID))
const iconSources = computed(() => lxnsAssetSources('icon', props.draft.player.iconId))
const namePlateSources = computed(() => lxnsAssetSources('plate', props.draft.player.namePlateId))
const danBadge = computed(() => danBadgePath(props.draft.player.courseRank))

const displayNickname = computed(() => props.draft.player.nickname?.trim() || '舞萌玩家')
const playerMonogram = computed(() => displayNickname.value.slice(0, 1).toUpperCase())

const hasPlayCount = computed(() => typeof props.draft.timeline.playCount === 'number' && props.draft.timeline.playCount >= 0)
const monthlyPlayAvg = computed(() => {
    if (!hasPlayCount.value) return '—'
    return ((props.draft.timeline.playCount ?? 0) / YEAR_SUMMARY_MONTHS).toFixed(1)
})

const currentDisplayRating = computed(() => {
    const val = props.draft.timeline.endRating ?? (props.draft.player.currentRating || null)
    return val != null && val > 0 ? val : null
})

const heroRatingVal = computed(() => currentDisplayRating.value)
const startRatingVal = computed(() => props.draft.timeline.startRating ?? null)
const endRatingVal = computed(() => currentDisplayRating.value)

const ratingDelta = computed(() => {
    if (startRatingVal.value == null || endRatingVal.value == null) return null
    return endRatingVal.value - startRatingVal.value
})
const ratingDeltaText = computed(() => {
    if (ratingDelta.value == null) return '—'
    return ratingDelta.value >= 0 ? `+${ratingDelta.value}` : String(ratingDelta.value)
})
const deltaToneClass = computed(() => {
    if (ratingDelta.value == null) return ''
    if (ratingDelta.value > 0) return 'is-up'
    if (ratingDelta.value < 0) return 'is-down'
    return ''
})

const trendChart = computed(() => {
    const pts = props.draft.timeline.trendPoints ?? []
    if (pts.length < 2) return null
    const w = 984
    const h = 76
    const padX = 16
    const padY = 12
    const ratings = pts.map(p => p.rating)
    const minVal = Math.min(...ratings)
    const maxVal = Math.max(...ratings)
    const span = Math.max(maxVal - minVal, 20)

    const coords = pts.map((p, idx) => {
        const x = padX + (idx / (pts.length - 1)) * (w - padX * 2)
        const y = h - padY - ((p.rating - minVal) / span) * (h - padY * 2)
        return {x, y}
    })

    const linePath = coords.map((c, i) => `${i === 0 ? 'M' : 'L'}${c.x.toFixed(1)},${c.y.toFixed(1)}`).join(' ')
    const areaPath = `${linePath} L${coords[coords.length - 1].x.toFixed(1)},${h - 2} L${coords[0].x.toFixed(1)},${h - 2} Z`

    return {
        w,
        h,
        minVal,
        maxVal,
        linePath,
        areaPath,
        first: coords[0],
        last: coords[coords.length - 1],
        gridY: [padY, Math.round(h / 2), h - padY],
    }
})

const hasChronicleData = computed(() =>
    hasPlayCount.value || startRatingVal.value != null || trendChart.value != null
)

const kpiStripClass = computed(() => {
    const hasStart = startRatingVal.value != null
    const hasDelta = ratingDelta.value != null
    const hasPlays = hasPlayCount.value
    if (hasStart && hasDelta && hasPlays) return 'is-three-col'
    if (hasStart && (hasDelta || hasPlays)) return 'is-two-col'
    if (!hasStart && hasPlays) return 'is-two-col-even'
    return 'is-one-col'
})

const spectrumMarkers = computed(() => {
    const mapPct = (val: number | null) => {
        if (val == null || val <= 0) return null
        return Math.max(2, Math.min(98, ((val - 10000) / 6500) * 100))
    }
    return {
        startPct: mapPct(startRatingVal.value),
        endPct: mapPct(endRatingVal.value),
    }
})

const visibleHighlightSlots = computed(() => {
    const slots = [0, 1, 2, 3].map(index => ({
        index,
        song: props.draft.highlightSongs?.[index] ?? null,
    }))
    if (props.interactive) return slots
    return slots.filter(s => s.song !== null)
})

const filledHighlightCount = computed(() =>
    (props.draft.highlightSongs ?? []).filter(s => s !== null && s !== undefined).length
)

const highlightGridClass = computed(() => {
    if (props.interactive) return 'is-grid-2'
    const count = visibleHighlightSlots.value.length
    if (count === 1) return 'is-single'
    return 'is-grid-2'
})

function isSpotlightSlot(pos: number): boolean {
    if (props.interactive) return false
    const count = visibleHighlightSlots.value.length
    return (count === 1 || count === 3) && pos === 0
}

const achievedPlateItems = computed(() =>
    (props.draft.achievedPlates ?? []).map(key => ({
        key,
        image: resolvePlateImage(key, props.allPlates),
    }))
)

const plateGridStyle = computed(() => {
    const count = achievedPlateItems.value.length
    if (count <= 2) {
        return {
            gridTemplateColumns: `repeat(${Math.max(count, 1)}, minmax(0, 340px))`,
            justifyContent: 'center',
        }
    }
    if (count === 3) return {gridTemplateColumns: 'repeat(3, minmax(0, 1fr))'}
    if (count === 4) return {gridTemplateColumns: 'repeat(4, minmax(0, 1fr))'}
    return {gridTemplateColumns: 'repeat(5, minmax(0, 1fr))'}
})

const hasWishSongs = computed(() => (props.draft.wishlist.songs?.length ?? 0) > 0)
const hasWishAreas = computed(() => (props.draft.wishlist.areas?.length ?? 0) > 0)
const hasAnyCollection = computed(() =>
    Boolean(props.draft.wishlist.trophy || props.draft.wishlist.frame || props.draft.wishlist.icon)
)
const targetRatingVal = computed(() => props.draft.wishlist.targetRating ?? null)
const targetPlateItems = computed(() =>
    (props.draft.wishlist.targetPlates ?? []).map(key => ({
        key,
        image: resolvePlateImage(key, props.allPlates),
    }))
)
const hasWishTarget = computed(() => targetRatingVal.value != null || targetPlateItems.value.length > 0)
const trimmedMessage = computed(() => (props.draft.wishlist.message ?? '').trim())
const hasWishMessage = computed(() => trimmedMessage.value.length > 0)

const hasRow5A = computed(() => hasWishSongs.value || hasWishAreas.value)
const hasRow5B = computed(() => hasWishTarget.value || hasAnyCollection.value)
const hasWishlistContent = computed(() => hasRow5A.value || hasRow5B.value || hasWishMessage.value)

const missingWishlistCount = computed(() => {
    let missing = 0
    if (!hasWishSongs.value) missing++
    if (!hasWishAreas.value) missing++
    if (!hasAnyCollection.value) missing++
    if (targetRatingVal.value == null) missing++
    if (targetPlateItems.value.length === 0) missing++
    if (!hasWishMessage.value) missing++
    return missing
})

const targetDiff = computed(() => {
    if (targetRatingVal.value == null || currentDisplayRating.value == null) return null
    return targetRatingVal.value - currentDisplayRating.value
})
const targetDeltaLabel = computed(() => {
    if (targetDiff.value == null) return ''
    return targetDiff.value > 0 ? `还需 +${targetDiff.value}` : '目标已达成'
})

const targetPlateGridStyle = computed(() => {
    const count = targetPlateItems.value.length
    const isFull = !hasAnyCollection.value
    if (isFull) {
        const cols = Math.min(Math.max(count, 1), 5)
        return {gridTemplateColumns: `repeat(${cols}, minmax(0, 1fr))`}
    }
    if (count <= 3) return {gridTemplateColumns: `repeat(${Math.max(count, 1)}, minmax(0, 1fr))`}
    if (count === 4) return {gridTemplateColumns: 'repeat(2, minmax(0, 1fr))'}
    return {gridTemplateColumns: 'repeat(3, minmax(0, 1fr))'}
})

function ratingTierGradient(ra: number | null): string {
    if (ra == null || ra < 1000) return '#94A3B8'
    if (ra >= 15000) return 'linear-gradient(90deg, #35B7EE 0%, #7C66F5 38%, #E25BA5 72%, #F5B82E 100%)'
    if (ra >= 14500) return 'linear-gradient(90deg, #D9C48C 0%, #F5E8B8 55%, #B89D5D 100%)'
    if (ra >= 14000) return 'linear-gradient(90deg, #E6A100 0%, #FFD644 55%, #C98200 100%)'
    if (ra >= 13000) return 'linear-gradient(90deg, #7C96B8 0%, #BBD0EB 55%, #6A82A3 100%)'
    if (ra >= 12000) return 'linear-gradient(90deg, #B56C3B 0%, #E09C67 55%, #995529 100%)'
    if (ra >= 10000) return '#8B4CE6'
    if (ra >= 7000) return '#E04458'
    if (ra >= 4000) return '#E68A1E'
    if (ra >= 2000) return '#28A745'
    return '#2E74E8'
}

function diffColor(idx: number): string {
    return DIFF_COLORS[idx] ?? DIFF_COLORS[3]
}

function diffZh(idx: number): string {
    return DIFF_NAMES_ZH[idx] ?? DIFF_NAMES_ZH[3]
}

function diffShortZh(idx: number): string {
    return DIFF_SHORT_ZH[idx] ?? DIFF_SHORT_ZH[3]
}

function slotDxStar(song: YearSummaryHighlightSong): number {
    if (!song.maxDx || song.maxDx <= 0) return 0
    return Math.min(dxScoreStar(song.dxScore, song.maxDx), 5)
}

function wishlistCoverSources(song: YearSummaryWishlistSong): string[] {
    const sources: string[] = []
    if (song.coverUrl) sources.push(song.coverUrl)
    if (song.songId > 0 && song.songId < 900000) {
        sources.push(...maimai_alternativeCover(song.songId))
    }
    sources.push('/assets/maimai/cover/0.png')
    return sources
}

function assetSources(kind: 'frame' | 'icon', asset: YearSummaryWishlistAsset): string[] {
    const list: string[] = []
    if (asset.imageUrl) list.push(asset.imageUrl)
    if (asset.id > 0) list.push(...lxnsAssetSources(kind, asset.id))
    return list
}

function areaGlyph(name: string): string {
    return (name || 'C').trim().slice(0, 1)
}

function hasSimplifiedChinese(text: string): boolean {
    return /[\u4e00-\u9fff]/.test(text) && !/[\u3040-\u30ff]/.test(text)
}

function onSelect(section: EditorSectionKey) {
    if (!props.interactive) return
    emit('select-section', section)
}

function onSelectHighlight(index: number) {
    if (!props.interactive) return
    emit('select-highlight-slot', index)
}
</script>

<style scoped>
.ys-poster {
    --night: #111629;
    --paper: #f7f8fc;
    --tint: #eceff7;
    --ink: #111629;
    --ink-2: #424b66;
    --ink-dark: #ffffff;
    --ink-dark-2: #b4c0dc;
    --rule: rgba(17, 22, 41, 0.12);
    --rule-dark: rgba(255, 255, 255, 0.14);
    --accent: #1e5ce6;
    --cyan: #5ee7ff;
    --rose: #d9386a;
    position: relative;
    width: 1080px;
    min-width: 1080px;
    background: var(--paper);
    color: var(--ink);
    font-family: 'Torus', 'PingFang SC', 'Hiragino Sans GB', 'Microsoft YaHei', 'Noto Sans SC', sans-serif;
    font-weight: 400;
    overflow: hidden;
    isolation: isolate;
}

.ys-num {
    font-family: 'Torus', 'PingFang SC', 'Hiragino Sans GB', 'Microsoft YaHei', 'Noto Sans SC', sans-serif;
    font-variant-numeric: tabular-nums;
}

.ys-arcade-num {
    font-family: 'SEGA NewRodin', 'Torus', sans-serif;
    font-variant-numeric: tabular-nums;
}

.ys-poster.is-interactive .ys-hero,
.ys-poster.is-interactive .ys-section,
.ys-poster.is-interactive .ys-gallery-band {
    cursor: pointer;
    transition: box-shadow 160ms ease-out;
}

.ys-poster.is-interactive .ys-hero:hover,
.ys-poster.is-interactive .ys-section:hover,
.ys-poster.is-interactive .ys-gallery-band:hover {
    box-shadow: inset 0 0 0 2px rgba(30, 92, 230, 0.45);
}

.ys-poster.is-interactive .is-active {
    box-shadow: inset 0 0 0 3px var(--accent);
}

/* Band 1: Luminous DX2026 Artwork Hero melting seamlessly into --paper (#F7F8FC) */
.ys-hero {
    position: relative;
    height: 460px;
    background: var(--paper);
    color: var(--ink);
    display: flex;
    flex-direction: column;
    justify-content: flex-end;
    border-bottom: 1px solid var(--rule);
    overflow: hidden;
}

.ys-hero-art {
    position: absolute;
    top: 0;
    left: 0;
    right: 0;
    height: 312px;
    z-index: 0;
}

.ys-hero-art :deep(img) {
    width: 100%;
    height: 100%;
    object-fit: cover;
    object-position: center 12%;
    display: block;
}

.ys-hero-veil {
    position: absolute;
    inset: 0;
    background: linear-gradient(
        180deg,
        rgba(247, 248, 252, 0) 0%,
        rgba(247, 248, 252, 0) 54%,
        rgba(247, 248, 252, 0.36) 72%,
        rgba(247, 248, 252, 0.85) 88%,
        rgba(247, 248, 252, 0.97) 95%,
        #f7f8fc 100%
    );
}

.ys-hero-logo {
    position: absolute;
    top: 18px;
    right: 40px;
    width: 196px;
    height: auto;
    z-index: 2;
    display: block;
    filter: drop-shadow(0 6px 16px rgba(17, 22, 41, 0.24));
}

.ys-hero-deck {
    position: relative;
    z-index: 2;
    padding: 0 48px 16px;
}

.ys-hero-masthead {
    display: flex;
    align-items: flex-end;
    justify-content: space-between;
    gap: 24px;
}

.ys-title-group {
    display: flex;
    align-items: baseline;
    gap: 16px;
    min-width: 0;
}

.ys-title {
    margin: 0;
    font-family: 'PingFang SC', 'Hiragino Sans GB', 'Microsoft YaHei', 'Noto Sans SC', 'Torus', sans-serif;
    font-size: 42px;
    font-weight: 700;
    line-height: 1.1;
    letter-spacing: -0.02em;
    color: var(--ink);
    text-shadow: 0 2px 14px rgba(247, 248, 252, 0.96);
    white-space: nowrap;
}

.ys-title-period {
    font-size: 20px;
    font-weight: 700;
    line-height: 1.25;
    color: var(--ink-2);
    letter-spacing: 0.02em;
    text-shadow: 0 1px 10px rgba(247, 248, 252, 0.96);
    white-space: nowrap;
}

.ys-hero-divider {
    height: 1px;
    background: var(--rule);
    margin: 8px 0 12px;
}

.ys-hero-bottom {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 24px;
}

.ys-identity {
    display: flex;
    align-items: center;
    gap: 16px;
    flex: 1;
    min-width: 0;
}

.ys-avatar {
    width: 92px;
    height: 92px;
    border-radius: 16px;
    overflow: hidden;
    flex-shrink: 0;
    background: #e4eaf6;
    box-shadow: 0 0 0 3px #ffffff, 0 10px 22px -10px rgba(17, 22, 41, 0.32);
}

.ys-avatar :deep(img) {
    width: 100%;
    height: 100%;
    object-fit: cover;
    display: block;
}

.ys-avatar-monogram {
    width: 100%;
    height: 100%;
    display: flex;
    align-items: center;
    justify-content: center;
    font-size: 36px;
    font-weight: 700;
    color: var(--accent);
    background: #e4eaf6;
}

.ys-identity-meta {
    flex: 1;
    min-width: 0;
    display: flex;
    flex-direction: column;
    gap: 8px;
}

.ys-nickname {
    font-family: 'Torus', 'PingFang SC', 'Hiragino Sans GB', 'Microsoft YaHei', 'Noto Sans SC', sans-serif;
    font-size: 40px;
    font-weight: 700;
    line-height: 1.12;
    letter-spacing: -0.015em;
    color: var(--ink);
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

.ys-nickname.is-long {
    font-size: 32px;
}

.ys-identity-badges {
    display: flex;
    align-items: center;
    gap: 10px;
    min-width: 0;
}

.ys-dan-badge {
    height: 38px;
    width: auto;
    object-fit: contain;
    flex-shrink: 0;
}

.ys-hero-right {
    width: 256px;
    flex-shrink: 0;
    display: flex;
    flex-direction: column;
    align-items: flex-end;
    justify-content: center;
    gap: 8px;
}

.ys-equipped-plate {
    width: 256px;
    height: 41px;
    border-radius: 6px;
    overflow: hidden;
    flex-shrink: 0;
    border: 1px solid rgba(17, 22, 41, 0.12);
    box-shadow: 0 5px 12px -6px rgba(17, 22, 41, 0.28);
    background: #dce2f0;
}

.ys-equipped-plate :deep(img) {
    width: 100%;
    height: 100%;
    object-fit: cover;
    display: block;
}

/* Shared Section Chrome (Quiet Editorial, Left Prism Accent Bar) */
.ys-section {
    padding: 20px 48px 22px;
    background: var(--paper);
}

.ys-section + .ys-section {
    border-top: 1px solid var(--rule);
}

.ys-sec-head {
    display: flex;
    align-items: baseline;
    justify-content: space-between;
    gap: 16px;
    padding-bottom: 10px;
    margin-bottom: 14px;
    border-bottom: 1px solid var(--rule);
}

.ys-sec-head.is-dark {
    border-bottom-color: var(--rule-dark);
}

.ys-sec-title {
    margin: 0;
    display: flex;
    align-items: center;
    gap: 12px;
    font-family: 'PingFang SC', 'Hiragino Sans GB', 'Microsoft YaHei', 'Noto Sans SC', 'Torus', sans-serif;
    font-size: 36px;
    font-weight: 700;
    line-height: 1.15;
    letter-spacing: -0.015em;
    color: var(--ink);
}

.ys-sec-title::before {
    content: '';
    width: 4px;
    height: 28px;
    border-radius: 2px;
    background: var(--accent);
    flex-shrink: 0;
}

.ys-sec-head.is-dark .ys-sec-title {
    color: #ffffff;
}

.ys-sec-head.is-dark .ys-sec-title::before {
    background: var(--cyan);
}

.ys-sec-caption {
    font-size: 20px;
    font-weight: 400;
    line-height: 1.3;
    color: var(--ink-2);
    white-space: nowrap;
}

.ys-sec-caption.is-accent {
    font-weight: 700;
    color: var(--accent);
}

.ys-section-omitted {
    margin: 16px 48px;
    padding: 18px 24px;
    border-radius: 10px;
    border: 1.5px dashed rgba(17, 22, 41, 0.25);
    background: #ffffff;
    text-align: center;
    font-size: 20px;
    font-weight: 700;
    color: var(--ink-2);
    cursor: pointer;
}

.ys-section-omitted:hover,
.ys-section-omitted.is-active {
    border-color: var(--accent);
    color: var(--accent);
}

/* Band 2: Paper-Flat Chronicle KPI Strip */
.ys-kpi-strip {
    display: grid;
    align-items: stretch;
}

.ys-kpi-strip.is-three-col {
    grid-template-columns: 48fr 25fr 27fr;
}

.ys-kpi-strip.is-two-col {
    grid-template-columns: 60fr 40fr;
}

.ys-kpi-strip.is-two-col-even {
    grid-template-columns: 1fr 1fr;
}

.ys-kpi-strip.is-one-col {
    grid-template-columns: 1fr;
}

.ys-kpi-cell {
    display: flex;
    flex-direction: column;
    justify-content: center;
    min-width: 0;
}

.ys-kpi-cell + .ys-kpi-cell {
    padding-left: 28px;
    border-left: 1px solid var(--rule);
}

.ys-kpi-cell:not(:last-child) {
    padding-right: 24px;
}

.ys-kpi-meta {
    display: flex;
    align-items: center;
    gap: 8px;
    font-size: 20px;
    font-weight: 400;
    line-height: 1.3;
    color: var(--ink-2);
    white-space: nowrap;
}

.ys-meta-sep {
    color: var(--accent);
    font-weight: 700;
}

.ys-ra-flow {
    margin-top: 6px;
    display: flex;
    align-items: baseline;
    gap: 12px;
    line-height: 1;
}

.ys-ra-start {
    font-size: 42px;
    font-weight: 700;
    color: var(--ink-2);
    letter-spacing: -0.02em;
}

.ys-ra-arrow {
    font-size: 32px;
    font-weight: 700;
    color: var(--accent);
}

.ys-ra-end {
    font-size: 58px;
    font-weight: 700;
    color: var(--ink);
    letter-spacing: -0.025em;
}

.ys-tier-bar {
    margin-top: 10px;
    height: 4px;
    width: 100%;
    max-width: 340px;
    border-radius: 2px;
}

.ys-tier-bar.is-target {
    max-width: 280px;
    margin-top: 10px;
}

.ys-hook-num-row {
    display: flex;
    align-items: baseline;
    gap: 6px;
    line-height: 1;
}

.ys-hook-num {
    font-size: 68px;
    font-weight: 700;
    line-height: 1;
    letter-spacing: -0.03em;
    color: var(--ink);
}

.ys-hook-num.is-compact {
    font-size: 56px;
}

.ys-hook-num.is-up {
    color: var(--accent);
}

.ys-hook-num.is-down {
    color: var(--rose);
}

.ys-hook-unit {
    font-size: 24px;
    font-weight: 700;
    color: var(--ink-2);
}

.ys-kpi-label {
    margin-top: 8px;
    font-size: 20px;
    font-weight: 400;
    line-height: 1.3;
    color: var(--ink-2);
    white-space: nowrap;
}

.ys-trend-wrap {
    margin-top: 14px;
    padding-top: 10px;
    border-top: 1px solid var(--rule);
}

.ys-trend-svg {
    width: 100%;
    height: 64px;
    display: block;
}

.ys-trend-footer {
    margin-top: 6px;
    display: flex;
    justify-content: space-between;
    font-size: 20px;
    font-weight: 400;
    line-height: 1.3;
    color: var(--ink-2);
}

.ys-spectrum-wrap {
    margin-top: 20px;
    padding-top: 14px;
    border-top: 1px solid var(--rule);
}

.ys-spectrum-bar {
    position: relative;
    height: 8px;
    border-radius: 4px;
    background: linear-gradient(90deg, #b8763e 0%, #8fa3bd 24%, #e8a700 46%, #d9c48c 64%, #4bc4f0 80%, #d9386a 100%);
}

.ys-spectrum-pin {
    position: absolute;
    top: 50%;
    width: 14px;
    height: 14px;
    border-radius: 50%;
    transform: translate(-50%, -50%);
    border: 2.5px solid #ffffff;
}

.ys-spectrum-pin.is-start {
    background: var(--accent);
}

.ys-spectrum-pin.is-end {
    background: var(--ink);
    width: 16px;
    height: 16px;
}

.ys-spectrum-ticks {
    margin-top: 8px;
    display: flex;
    justify-content: space-between;
    font-size: 20px;
    color: var(--ink-2);
}

/* Band 3: Paper-Flat Highlight Tracks (Zero Card-in-Card, Aligned Media Rows) */
.ys-highlight-grid {
    display: grid;
    gap: 14px 28px;
}

.ys-highlight-grid.is-grid-2 {
    grid-template-columns: repeat(2, minmax(0, 1fr));
}

.ys-highlight-grid.is-single {
    grid-template-columns: minmax(0, 1fr);
}

.ys-track-entry {
    display: flex;
    flex-direction: column;
    min-width: 0;
    padding: 10px 0 10px;
    border-top: 3px solid var(--diff, #9644dc);
    border-bottom: 1px solid var(--rule);
}

.ys-track-entry.is-empty-slot {
    border-top: none;
    border-bottom: none;
    padding: 0;
}

.ys-track-entry.is-spotlight {
    grid-column: 1 / -1;
    background: var(--tint);
    border-radius: 10px;
    border-bottom: none;
    padding: 14px 20px 12px;
}

.ys-track-entry.is-clickable:hover {
    background: rgba(30, 92, 230, 0.04);
}

.ys-track-tag {
    margin-bottom: 6px;
    font-size: 22px;
    font-weight: 700;
    line-height: 1.24;
    color: var(--accent);
    display: -webkit-box;
    -webkit-box-orient: vertical;
    -webkit-line-clamp: 2;
    overflow: hidden;
}

.ys-track-media {
    margin-top: auto;
    display: flex;
    align-items: stretch;
    gap: 16px;
    min-width: 0;
}

.ys-track-jacket {
    position: relative;
    width: 116px;
    height: 116px;
    border-radius: 8px;
    overflow: hidden;
    flex-shrink: 0;
    background: #dce2f0;
}

.ys-track-entry.is-spotlight .ys-track-jacket {
    width: 136px;
    height: 136px;
}

.ys-jacket-img {
    width: 100%;
    height: 100%;
}

.ys-jacket-img :deep(img) {
    width: 100%;
    height: 100%;
    object-fit: cover;
    display: block;
}

.ys-type-mark {
    position: absolute;
    left: 4px;
    bottom: 4px;
    height: 20px;
    width: auto;
    z-index: 2;
    filter: drop-shadow(0 1px 2px rgba(0, 0, 0, 0.5));
}

.ys-track-core {
    flex: 1;
    min-width: 0;
    height: 116px;
    display: flex;
    flex-direction: column;
    justify-content: space-between;
}

.ys-track-entry.is-spotlight .ys-track-core {
    height: 136px;
}

.ys-track-title {
    font-family: 'SEGA NewRodin', 'PingFang SC', 'Microsoft YaHei', sans-serif;
    font-size: 25px;
    font-weight: 700;
    line-height: 1.22;
    color: var(--ink);
    display: -webkit-box;
    -webkit-box-orient: vertical;
    -webkit-line-clamp: 2;
    overflow: hidden;
    word-break: break-word;
}

.ys-track-entry.is-spotlight .ys-track-title {
    font-size: 32px;
}

.ys-track-title.is-zh {
    font-family: 'PingFang SC', 'Hiragino Sans GB', 'Microsoft YaHei', 'Noto Sans SC', sans-serif;
    font-weight: 700;
}

.ys-track-ach-row {
    display: flex;
    align-items: flex-end;
    justify-content: space-between;
    gap: 10px;
}

.ys-track-entry.is-spotlight .ys-track-ach-row {
    justify-content: flex-start;
    gap: 20px;
}

.ys-ach {
    display: inline-flex;
    align-items: baseline;
    line-height: 1;
    color: var(--ink);
}

.ys-ach-int {
    font-size: 46px;
    font-weight: 700;
    letter-spacing: -0.025em;
}

.ys-ach-frac {
    font-size: 24px;
    font-weight: 700;
    color: var(--ink-2);
}

.ys-track-entry.is-spotlight .ys-ach-int {
    font-size: 62px;
}

.ys-track-entry.is-spotlight .ys-ach-frac {
    font-size: 28px;
}

.ys-rank-img {
    height: 38px;
    width: auto;
    object-fit: contain;
    flex-shrink: 0;
}

.ys-track-entry.is-spotlight .ys-rank-img {
    height: 46px;
}

.ys-track-footer {
    margin-top: 8px;
    min-height: 28px;
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 8px;
}

.ys-track-entry.is-spotlight .ys-track-footer {
    margin-top: 10px;
    padding-top: 10px;
    border-top: 1px solid var(--rule);
}

.ys-track-telemetry {
    display: flex;
    align-items: center;
    gap: 8px;
    min-width: 0;
    white-space: nowrap;
    font-size: 20px;
    line-height: 1.2;
    color: var(--ink-2);
}

.ys-diff-tag {
    display: inline-flex;
    align-items: center;
    gap: 6px;
    font-weight: 700;
    color: var(--ink);
}

.ys-diff-pip {
    width: 10px;
    height: 10px;
    border-radius: 50%;
    background: var(--diff, #9644dc);
    flex-shrink: 0;
}

.ys-ra-val {
    font-weight: 700;
    color: var(--ink);
}

.ys-dx-val,
.ys-pc-val {
    font-size: 19px;
    font-weight: 400;
    color: var(--ink-2);
}

.ys-track-badges {
    display: flex;
    align-items: center;
    gap: 4px;
    flex-shrink: 0;
}

.ys-badge-icon {
    height: 26px;
    width: auto;
    object-fit: contain;
}

.ys-dx-star {
    height: 22px;
    width: auto;
    object-fit: contain;
}

.ys-track-empty {
    min-height: 186px;
    border: 1.5px dashed rgba(17, 22, 41, 0.24);
    border-radius: 10px;
    background: #ffffff;
    display: flex;
    flex-direction: column;
    align-items: center;
    justify-content: center;
    gap: 10px;
    padding: 20px 16px;
    color: var(--ink-2);
    font-size: 20px;
    font-weight: 700;
}

.ys-empty-plus {
    width: 40px;
    height: 40px;
    border-radius: 50%;
    border: 1.5px solid rgba(17, 22, 41, 0.26);
    display: flex;
    align-items: center;
    justify-content: center;
    font-size: 24px;
    line-height: 1;
}

/* Band 4: Pure Matte Obsidian Gallery Band */
.ys-gallery-band {
    background: var(--night);
    color: var(--ink-dark);
    border-top: 1px solid var(--rule-dark);
    border-bottom: 1px solid var(--rule-dark);
}

.ys-gallery-inner {
    padding: 20px 48px 24px;
}

.ys-plate-ledger {
    display: flex;
    align-items: baseline;
    gap: 20px;
    font-size: 22px;
    font-weight: 700;
    color: #ffffff;
}

.ys-plate-ledger em {
    font-style: normal;
    font-weight: 400;
    color: var(--ink-dark-2);
    margin-right: 4px;
}

.ys-plate-grid {
    display: grid;
    gap: 12px 14px;
}

.ys-gallery-band.is-dense .ys-plate-grid {
    gap: 8px 12px;
}

.ys-plate-item {
    display: flex;
    flex-direction: column;
    gap: 5px;
}

.ys-gallery-band.is-dense .ys-plate-item {
    gap: 4px;
}

.ys-plate-frame {
    width: 100%;
    aspect-ratio: 720 / 116;
    border-radius: 5px;
    overflow: hidden;
    border: 1px solid rgba(255, 255, 255, 0.16);
}

.ys-plate-img {
    width: 100%;
    height: 100%;
    object-fit: cover;
    display: block;
}

.ys-plate-fallback {
    width: 100%;
    height: 100%;
    display: flex;
    align-items: center;
    justify-content: center;
    background: rgba(255, 255, 255, 0.1);
    color: #ffffff;
    font-size: 20px;
    font-weight: 700;
}

.ys-plate-fallback.is-light {
    background: #e2e7f2;
    color: var(--ink);
}

.ys-plate-name {
    font-size: 22px;
    font-weight: 700;
    line-height: 1.2;
    color: #e8eef9;
    text-align: center;
}

.ys-gallery-band.is-dense .ys-plate-name {
    font-size: 20px;
}

/* Band 5: Next Version Wishlist (DX2027 CiRCLE) */
.ys-wish-subhead {
    margin: 0 0 10px;
    font-size: 23px;
    font-weight: 700;
    line-height: 1.22;
    color: var(--ink);
}

.ys-wish-row-a {
    display: grid;
    grid-template-columns: repeat(2, minmax(0, 1fr));
    gap: 32px;
    align-items: start;
}

.ys-wish-row-a.is-single {
    grid-template-columns: minmax(0, 1fr);
}

.ys-wish-block {
    min-width: 0;
}

.ys-wish-list {
    display: flex;
    flex-direction: column;
    gap: 10px;
}

.ys-wish-list.is-horizontal {
    display: grid;
    grid-template-columns: repeat(auto-fit, minmax(290px, 1fr));
    gap: 14px 24px;
}

.ys-wish-song,
.ys-wish-area {
    display: flex;
    align-items: center;
    gap: 12px;
    min-width: 0;
}

.ys-wish-cover {
    width: 58px;
    height: 58px;
    border-radius: 8px;
    overflow: hidden;
    flex-shrink: 0;
    background: #dce2f0;
}

.ys-wish-cover :deep(img) {
    width: 100%;
    height: 100%;
    object-fit: cover;
    display: block;
}

.ys-area-ring {
    width: 56px;
    height: 56px;
    border-radius: 50%;
    overflow: hidden;
    flex-shrink: 0;
    display: flex;
    align-items: center;
    justify-content: center;
    background: #ffffff;
    border: 2px solid rgba(30, 92, 230, 0.28);
}

.ys-area-ring.has-icon {
    border: 2px solid #ffffff;
    background: transparent;
}

.ys-area-ring :deep(img) {
    width: 100%;
    height: 100%;
    object-fit: cover;
    display: block;
}

.ys-area-glyph {
    font-size: 22px;
    font-weight: 700;
    color: var(--accent);
}

.ys-wish-song-meta,
.ys-wish-area-meta {
    flex: 1;
    min-width: 0;
}

.ys-wish-item-title {
    font-size: 22px;
    font-weight: 700;
    line-height: 1.22;
    color: var(--ink);
    display: -webkit-box;
    -webkit-box-orient: vertical;
    -webkit-line-clamp: 2;
    overflow: hidden;
    word-break: break-word;
}

.ys-wish-item-sub {
    margin-top: 3px;
    display: flex;
    align-items: center;
    gap: 7px;
    font-size: 20px;
    font-weight: 400;
    line-height: 1.22;
    color: var(--ink-2);
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

.ys-diff-dot {
    width: 10px;
    height: 10px;
    border-radius: 50%;
    flex-shrink: 0;
}

.ys-sub-sep {
    color: var(--ink-2);
}

.ys-sub-tag {
    font-weight: 700;
    color: var(--ink);
}

/* 5B: Targets & Collections (align-items: start — never stretches sibling) */
.ys-wish-row-b {
    display: grid;
    grid-template-columns: repeat(2, minmax(0, 1fr));
    gap: 32px;
    align-items: start;
}

.ys-wish-row-b.is-single {
    grid-template-columns: minmax(0, 1fr);
}

.ys-wish-row-b.has-top-rule {
    margin-top: 14px;
    padding-top: 14px;
    border-top: 1px solid var(--rule);
}

.ys-target-panel {
    display: flex;
    flex-direction: column;
    gap: 16px;
    min-width: 0;
}

.ys-target-ra-main {
    display: flex;
    align-items: baseline;
    flex-wrap: wrap;
    gap: 14px;
    line-height: 1;
}

.ys-target-ra-num {
    font-size: 56px;
    font-weight: 700;
    letter-spacing: -0.025em;
    color: var(--ink);
}

.ys-target-gap-pill {
    padding: 5px 14px;
    border-radius: 6px;
    background: rgba(30, 92, 230, 0.1);
    font-size: 22px;
    font-weight: 700;
    line-height: 1.2;
    color: var(--accent);
}

.ys-target-current {
    margin-top: 8px;
    font-size: 20px;
    font-weight: 400;
    color: var(--ink-2);
}

.ys-target-plates-row {
    display: grid;
    gap: 12px;
}

.ys-target-plate {
    display: flex;
    flex-direction: column;
    gap: 6px;
    min-width: 0;
}

.ys-target-plate-frame {
    width: 100%;
    aspect-ratio: 720 / 116;
    border-radius: 5px;
    overflow: hidden;
    border: 1px solid var(--rule);
}

.ys-target-plate-img {
    width: 100%;
    height: 100%;
    object-fit: cover;
    display: block;
}

.ys-target-plate-name {
    font-size: 20px;
    font-weight: 700;
    line-height: 1.2;
    color: var(--ink-2);
    text-align: center;
}

/* Flat Matte Tint Collection Tray */
.ys-collection-tray {
    background: var(--tint);
    border-radius: 10px;
    padding: 14px 18px;
    min-width: 0;
}

.ys-wish-collections {
    display: flex;
    flex-direction: column;
    gap: 10px;
}

.ys-col-entry {
    display: flex;
    flex-direction: column;
    gap: 5px;
}

.ys-col-frame-preview {
    width: 100%;
    height: 100px;
    border-radius: 6px;
    overflow: hidden;
    background: #dce2f0;
}

.ys-col-frame-preview :deep(img) {
    width: 100%;
    height: 100%;
    object-fit: cover;
    display: block;
}

.ys-col-caption {
    display: flex;
    align-items: baseline;
    justify-content: space-between;
    gap: 10px;
    font-size: 20px;
    font-weight: 700;
    line-height: 1.25;
    color: var(--ink);
}

.ys-col-caption span {
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

.ys-col-caption small {
    flex-shrink: 0;
    font-size: 20px;
    font-weight: 400;
    color: var(--ink-2);
}

.ys-col-icon-row {
    display: flex;
    align-items: center;
    gap: 14px;
}

.ys-col-icon-preview {
    width: 48px;
    height: 48px;
    border-radius: 9px;
    overflow: hidden;
    flex-shrink: 0;
    background: #dce2f0;
}

.ys-col-icon-preview :deep(img) {
    width: 100%;
    height: 100%;
    object-fit: cover;
    display: block;
}

.ys-col-icon-text {
    flex: 1;
    min-width: 0;
    display: flex;
    align-items: baseline;
    justify-content: space-between;
    gap: 10px;
}

.ys-col-icon-name {
    font-size: 22px;
    font-weight: 700;
    color: var(--ink);
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

.ys-col-icon-kind {
    flex-shrink: 0;
    font-size: 20px;
    color: var(--ink-2);
}

/* 5C: Full-Width Editorial Message */
.ys-letter-band {
    background: #ffffff;
    border: 1px solid var(--rule);
    border-left: 4px solid var(--accent);
    border-radius: 8px;
    padding: 14px 24px;
}

.ys-letter-band.has-top-gap {
    margin-top: 14px;
}

.ys-note-text {
    margin: 0;
    font-family: 'LXGW WenKai', 'Kaiti SC', 'STKaiti', 'KaiTi', 'PingFang SC', 'Microsoft YaHei', serif;
    font-size: 26px;
    font-weight: 400;
    line-height: 1.56;
    color: var(--ink);
    white-space: pre-wrap;
    word-break: break-word;
}

.ys-note-text.is-long {
    font-size: 23px;
    line-height: 1.5;
}

/* CRITICAL DEFENSE: Web interactive mode skips 25.5MB LXGW WenKai font download */
.ys-poster.is-interactive .ys-note-text {
    font-family: 'Kaiti SC', 'STKaiti', 'KaiTi', 'PingFang SC', 'Microsoft YaHei', serif;
}

.ys-letter-sign {
    margin-top: 6px;
    text-align: right;
    font-size: 20px;
    font-weight: 400;
    color: var(--ink-2);
}

.ys-wish-partial-hint {
    margin-top: 12px;
    padding: 10px 16px;
    border-radius: 8px;
    border: 1.5px dashed rgba(17, 22, 41, 0.22);
    background: #ffffff;
    text-align: center;
    font-size: 20px;
    font-weight: 700;
    color: var(--ink-2);
}

/* Band 6: Deep Obsidian Brand Footer (64px) */
.ys-footer {
    height: 64px;
    padding: 0 48px;
    background: var(--night);
    color: var(--ink-dark);
    display: flex;
    align-items: center;
    justify-content: space-between;
}

.ys-footer-brand {
    display: flex;
    align-items: center;
    gap: 12px;
    font-size: 22px;
    font-weight: 700;
    color: #ffffff;
}

.ys-footer-ring {
    width: 24px;
    height: 24px;
    flex-shrink: 0;
}

.ys-footer-meta {
    font-size: 20px;
    font-weight: 400;
    color: var(--ink-dark-2);
}
</style>
