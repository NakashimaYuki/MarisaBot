<template>
    <article class="ys-poster" :class="{ 'is-interactive': interactive }">
        <div class="ys-prism-ambient" aria-hidden="true"></div>

        <!-- Hero: Full-bleed DX2026 artwork with engraved maimai ring motif -->
        <header
            class="ys-hero"
            :class="{ 'is-active': interactive && activeSection === 'profile' }"
            @click="onSelect('profile')"
        >
            <div class="ys-hero-art">
                <fallback-image :key="draft.heroFrameId" :src="heroFrameSources" fallback="/assets/maimai/pic/mai_splash.png" alt=""/>
                <div class="ys-hero-veil"></div>
            </div>

            <!-- Engraved architectural maimai ring arc echoing the arcade cabinet -->
            <svg class="ys-hero-ring" viewBox="0 0 420 420" fill="none" aria-hidden="true">
                <circle cx="210" cy="210" r="186" stroke="rgba(20, 25, 43, 0.08)" stroke-width="1"/>
                <circle cx="210" cy="210" r="168" stroke="rgba(20, 25, 43, 0.05)" stroke-width="1" stroke-dasharray="4 8"/>
                <g fill="rgba(20, 25, 43, 0.14)">
                    <circle cx="281" cy="38" r="3"/>
                    <circle cx="382" cy="139" r="3"/>
                    <circle cx="382" cy="281" r="3"/>
                    <circle cx="281" cy="382" r="3"/>
                    <circle cx="139" cy="382" r="3"/>
                    <circle cx="38" cy="281" r="3"/>
                    <circle cx="38" cy="139" r="3"/>
                    <circle cx="139" cy="38" r="3"/>
                </g>
            </svg>

            <img src="/assets/maimai/pic/logo_2026.png" alt="舞萌DX 2026" class="ys-hero-logo"/>

            <div class="ys-hero-horizon">
                <div class="ys-identity">
                    <div class="ys-avatar">
                        <fallback-image v-if="iconSources.length" :key="`icon-${draft.player.iconId}`" :src="iconSources" fallback="" alt=""/>
                        <div v-else class="ys-avatar-monogram">{{ playerMonogram }}</div>
                    </div>

                    <div class="ys-identity-meta">
                        <div v-if="draft.player.trophyName || danBadge" class="ys-identity-top">
                            <mai-trophy-plate
                                v-if="draft.player.trophyName"
                                :name="draft.player.trophyName"
                                :color="draft.player.trophyColor"
                                size="md"
                            />
                            <img v-if="danBadge" :src="danBadge" alt="" class="ys-dan-badge"/>
                        </div>

                        <div class="ys-nickname-row">
                            <div class="ys-nickname">{{ displayNickname }}</div>
                            <div v-if="namePlateSources.length" class="ys-equipped-plate">
                                <fallback-image :key="`plate-${draft.player.namePlateId}`" :src="namePlateSources" fallback="" alt=""/>
                            </div>
                        </div>
                    </div>
                </div>

                <div class="ys-masthead">
                    <div class="ys-year-watermark ys-num" aria-hidden="true">2026</div>
                    <h1 class="ys-title">舞萌DX 2026 版本总结</h1>
                    <div class="ys-title-meta ys-num">2026.06.11 – 2026.12.11</div>
                </div>
            </div>
        </header>

        <!-- Section: Version Chronicle with maimai 8-key circular dial & Rating curve -->
        <section
            class="ys-section ys-chronicle"
            :class="{ 'is-active': interactive && activeSection === 'timeline' }"
            @click="onSelect('timeline')"
        >
            <div class="ys-sec-head">
                <h2 class="ys-sec-title">版本历程</h2>
                <span class="ys-sec-caption">半年度游玩与 Rating 轨迹</span>
            </div>

            <div class="ys-chronicle-grid">
                <!-- Maimai 8-segment circular play dial -->
                <div class="ys-dial-panel">
                    <div class="ys-dial-wrap">
                        <svg class="ys-dial-svg" viewBox="0 0 212 212" fill="none" aria-hidden="true">
                            <defs>
                                <linearGradient id="ysDialRing" x1="20" y1="20" x2="192" y2="192" gradientUnits="userSpaceOnUse">
                                    <stop offset="0%" stop-color="#35B7EE"/>
                                    <stop offset="48%" stop-color="#766AF0"/>
                                    <stop offset="100%" stop-color="#E264A7"/>
                                </linearGradient>
                            </defs>
                            <circle cx="106" cy="106" r="96" stroke="rgba(20, 25, 43, 0.08)" stroke-width="1.5"/>
                            <circle
                                cx="106"
                                cy="106"
                                r="86"
                                stroke="url(#ysDialRing)"
                                stroke-width="3.5"
                                stroke-dasharray="58 9.5"
                                stroke-linecap="round"
                                transform="rotate(-112.5 106 106)"
                            />
                            <g fill="#14192B" fill-opacity="0.22">
                                <circle cx="143" cy="17" r="2.6"/>
                                <circle cx="195" cy="69" r="2.6"/>
                                <circle cx="195" cy="143" r="2.6"/>
                                <circle cx="143" cy="195" r="2.6"/>
                                <circle cx="69" cy="195" r="2.6"/>
                                <circle cx="17" cy="143" r="2.6"/>
                                <circle cx="17" cy="69" r="2.6"/>
                                <circle cx="69" cy="17" r="2.6"/>
                            </g>
                        </svg>
                        <div class="ys-dial-center">
                            <span class="ys-dial-kicker">版本游玩</span>
                            <div class="ys-dial-val ys-num">
                                <template v-if="hasPlayCount">
                                    <b>{{ draft.timeline.playCount }}</b>
                                    <small>次</small>
                                </template>
                                <span v-else class="ys-dial-empty">{{ interactive ? '点击填写' : '—' }}</span>
                            </div>
                            <div class="ys-dial-sub ys-num">
                                <template v-if="hasPlayCount">月均 {{ monthlyPlayAvg }} 次</template>
                                <template v-else>周期 6 个月</template>
                            </div>
                        </div>
                    </div>
                </div>

                <!-- Rating Progression & Trend Curve -->
                <div class="ys-rating-stage">
                    <div class="ys-rating-compare">
                        <div class="ys-rating-endpoint">
                            <div class="ys-endpoint-meta">
                                <span class="ys-endpoint-title">版本初</span>
                                <span v-if="draft.timeline.startRatingDate" class="ys-endpoint-date ys-num">{{ draft.timeline.startRatingDate }}</span>
                            </div>
                            <mai-dx-rating-plate :rating="startRatingVal" :width="256"/>
                        </div>

                        <div class="ys-rating-delta">
                            <div class="ys-delta-value ys-num" :class="deltaToneClass">{{ ratingDeltaText }}</div>
                            <div class="ys-delta-rule"></div>
                            <div class="ys-delta-label">版本涨幅</div>
                        </div>

                        <div class="ys-rating-endpoint is-right">
                            <div class="ys-endpoint-meta">
                                <span class="ys-endpoint-title">版本末</span>
                                <span v-if="draft.timeline.endRatingDate" class="ys-endpoint-date ys-num">{{ draft.timeline.endRatingDate }}</span>
                            </div>
                            <mai-dx-rating-plate :rating="endRatingVal" :width="256"/>
                        </div>
                    </div>

                    <div v-if="trendChart" class="ys-trend-wrap">
                        <svg class="ys-trend-svg" :viewBox="`0 0 ${trendChart.w} ${trendChart.h}`" preserveAspectRatio="none">
                            <defs>
                                <linearGradient id="ysTrendStroke" x1="0%" y1="0%" x2="100%" y2="0%">
                                    <stop offset="0%" stop-color="#2E8EE6"/>
                                    <stop offset="55%" stop-color="#6B66EC"/>
                                    <stop offset="100%" stop-color="#D95EA2"/>
                                </linearGradient>
                                <linearGradient id="ysTrendArea" x1="0%" y1="0%" x2="0%" y2="100%">
                                    <stop offset="0%" stop-color="#4A7BE8" stop-opacity="0.18"/>
                                    <stop offset="100%" stop-color="#4A7BE8" stop-opacity="0"/>
                                </linearGradient>
                            </defs>
                            <line
                                v-for="y in trendChart.gridY"
                                :key="y"
                                x1="12"
                                :x2="trendChart.w - 12"
                                :y1="y"
                                :y2="y"
                                stroke="rgba(20, 25, 43, 0.07)"
                                stroke-dasharray="3 5"
                            />
                            <path :d="trendChart.areaPath" fill="url(#ysTrendArea)"/>
                            <path :d="trendChart.linePath" fill="none" stroke="url(#ysTrendStroke)" stroke-width="2.5" stroke-linecap="round" stroke-linejoin="round"/>
                            <circle :cx="trendChart.first.x" :cy="trendChart.first.y" r="4.5" fill="#2E8EE6" stroke="#F2F4F9" stroke-width="2"/>
                            <circle :cx="trendChart.last.x" :cy="trendChart.last.y" r="5" fill="#D95EA2" stroke="#F2F4F9" stroke-width="2"/>
                        </svg>
                        <div class="ys-trend-footer ys-num">
                            <span>起始 {{ trendChart.minVal }}</span>
                            <span>落雪 Rating 历史曲线</span>
                            <span>峰值 {{ trendChart.maxVal }}</span>
                        </div>
                    </div>

                    <div v-else class="ys-spectrum-wrap">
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
                </div>
            </div>
        </section>

        <!-- Section: Highlight Tracks (Exhibition Plaque + Ambient Jewel Track Plates) -->
        <section
            class="ys-section ys-highlights"
            :class="{ 'is-active': interactive && activeSection === 'highlights' }"
            @click="onSelect('highlights')"
        >
            <div class="ys-sec-head">
                <h2 class="ys-sec-title">含金量代表曲</h2>
                <span class="ys-sec-caption">本版本最值得铭记的四首乐曲</span>
            </div>

            <div v-if="visibleHighlightSlots.length > 0" class="ys-highlight-grid" :class="{ 'is-single': visibleHighlightSlots.length === 1 }">
                <div
                    v-for="slot in visibleHighlightSlots"
                    :key="slot.index"
                    class="ys-track-entry"
                    :class="{ 'is-clickable': interactive }"
                    :style="slot.song ? { '--diff': diffColor(slot.song.levelIndex) } : undefined"
                    @click.stop="onSelectHighlight(slot.index)"
                >
                    <template v-if="slot.song">
                        <!-- Exhibition curator plaque outside the track plate -->
                        <div class="ys-track-plaque">
                            <span class="ys-plaque-index ys-num">{{ String(slot.index + 1).padStart(2, '0') }}</span>
                            <span class="ys-plaque-tag">{{ slot.song.tag || `代表曲 ${slot.index + 1}` }}</span>
                            <span class="ys-plaque-ds ys-num">
                                <i class="ys-diff-pip"></i>
                                {{ slot.song.constant.toFixed(1) }}
                                <b>RA {{ slot.song.rating }}</b>
                            </span>
                        </div>

                        <!-- Luminous jewel track plate with subtle cover ambient wash -->
                        <div class="ys-track-plate">
                            <div class="ys-track-ambient" aria-hidden="true">
                                <fallback-image :key="`amb-${slot.song.songId}`" :src="maimai_alternativeCover(slot.song.songId)" fallback="/assets/maimai/cover/0.png" alt=""/>
                            </div>
                            <div class="ys-track-wash" aria-hidden="true"></div>

                            <div class="ys-track-jacket">
                                <div class="ys-jacket-img">
                                    <fallback-image :key="`hl-${slot.song.songId}`" :src="maimai_alternativeCover(slot.song.songId)" fallback="/assets/maimai/cover/0.png" alt=""/>
                                </div>
                                <img :src="`/assets/maimai/pic/type_${slot.song.type.toLowerCase()}.png`" class="ys-type-mark" alt=""/>
                            </div>

                            <div class="ys-track-info">
                                <div class="ys-track-title" :class="{ 'is-zh': hasSimplifiedChinese(slot.song.title) }">{{ slot.song.title }}</div>

                                <div class="ys-track-ach-row">
                                    <div class="ys-ach ys-arcade-num"><span class="ys-ach-int">{{ Math.floor(slot.song.achievement) }}</span><span class="ys-ach-frac">.{{ slot.song.achievement.toFixed(4).split('.')[1] }}%</span></div>
                                    <img
                                        :src="`/assets/maimai/pic/rank_summary_${(slot.song.rank || calcRank(slot.song.achievement)).toLowerCase()}.png`"
                                        class="ys-rank-img"
                                        alt=""
                                    />
                                </div>

                                <div class="ys-track-meta-row">
                                    <div class="ys-track-badges">
                                        <img :src="`/assets/maimai/pic/icon_${slot.song.fc || 'blank'}.png`" class="ys-badge-icon" alt=""/>
                                        <img :src="`/assets/maimai/pic/icon_${slot.song.fs || 'blank'}.png`" class="ys-badge-icon" alt=""/>
                                        <img
                                            v-if="slotDxStar(slot.song) > 0"
                                            :src="`/assets/maimai/pic/music_icon_dxstar_${slotDxStar(slot.song)}.png`"
                                            class="ys-dx-star"
                                            alt=""
                                        />
                                    </div>
                                    <div class="ys-track-dx ys-num">
                                        <span v-if="slot.song.maxDx > 0"><b>{{ slot.song.dxScore }}</b>/{{ slot.song.maxDx }}</span>
                                        <span v-else-if="slot.song.dxScore > 0">DX {{ slot.song.dxScore }}</span>
                                        <span v-if="slot.song.playCount" class="ys-track-pc">PC {{ slot.song.playCount }}</span>
                                    </div>
                                </div>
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

            <div v-else class="ys-quiet-empty">暂未选择含金量代表曲</div>
        </section>

        <!-- Section: Dark Obsidian Gallery Showcase — 2026 Achieved Plates -->
        <section
            v-if="achievedPlateItems.length > 0"
            class="ys-gallery-band"
            :class="{ 'is-active': interactive && activeSection === 'plates' }"
            @click="onSelect('plates')"
        >
            <div class="ys-gallery-glint" aria-hidden="true"></div>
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
            class="ys-gallery-omitted"
            :class="{ 'is-active': activeSection === 'plates' }"
            @click="onSelect('plates')"
        >
            <span>2026 取得牌子：无（导出图片时将自动隐藏此板块，点击可勾选）</span>
        </section>

        <!-- Section: Next Version Wishlist (Asymmetric CiRCLE Folio) -->
        <section
            class="ys-section ys-wishlist"
            :class="{ 'is-active': interactive && activeSection === 'wishlist' }"
            @click="onSelect('wishlist')"
        >
            <div class="ys-sec-head">
                <h2 class="ys-sec-title">下版本心愿单</h2>
                <span class="ys-sec-caption">舞萌DX 2027 · CiRCLE</span>
            </div>

            <!-- Asymmetric 2-zone top spread: Left (Songs + Areas) | Right (Recessed Collection Display Tray) -->
            <div class="ys-wish-asymmetric">
                <div class="ys-wish-left-stack">
                    <div class="ys-wish-block">
                        <h3 class="ys-wish-subhead">想玩的乐曲</h3>
                        <div v-if="draft.wishlist.songs.length > 0" class="ys-wish-songs">
                            <div v-for="(song, i) in draft.wishlist.songs" :key="`${song.songId}-${i}`" class="ys-wish-song">
                                <div class="ys-wish-cover">
                                    <fallback-image :key="`ws-${song.songId}-${i}`" :src="wishlistCoverSources(song)" fallback="/assets/maimai/cover/0.png" alt=""/>
                                </div>
                                <div class="ys-wish-song-meta">
                                    <div class="ys-wish-song-title">{{ song.title }}</div>
                                    <div class="ys-wish-song-sub ys-num">
                                        <span class="ys-diff-dot" :style="{ background: diffColor(song.levelIndex) }"></span>
                                        <span>{{ diffZh(song.levelIndex) }} {{ song.level || (song.constant > 0 ? song.constant.toFixed(1) : '') }}</span>
                                        <span class="ys-sub-tag">{{ song.type }}</span>
                                        <span v-if="song.songId > 0 && song.songId < 900000" class="ys-sub-id">#{{ song.songId }}</span>
                                    </div>
                                </div>
                            </div>
                        </div>
                        <div v-else class="ys-wish-empty">{{ interactive ? '点击挑选 CiRCLE 想玩乐曲' : '未填写' }}</div>
                    </div>

                    <div class="ys-wish-block">
                        <h3 class="ys-wish-subhead">想玩的区域</h3>
                        <div v-if="draft.wishlist.areas.length > 0" class="ys-wish-areas">
                            <div v-for="(area, i) in draft.wishlist.areas" :key="`${area.id}-${i}`" class="ys-wish-area">
                                <div class="ys-area-ring" :class="{ 'has-icon': Boolean(area.iconUrl) }">
                                    <fallback-image v-if="area.iconUrl" :key="`wa-${area.id}-${i}`" :src="[area.iconUrl]" fallback="" alt=""/>
                                    <span v-else class="ys-area-glyph">{{ areaGlyph(area.name) }}</span>
                                </div>
                                <div class="ys-wish-area-meta">
                                    <div class="ys-wish-area-name">{{ area.name }}</div>
                                    <div class="ys-wish-area-sub ys-num">
                                        <span v-if="area.id > 0">#{{ area.id }}</span>
                                        <span v-if="area.jpName">{{ area.jpName }}</span>
                                    </div>
                                </div>
                            </div>
                        </div>
                        <div v-else class="ys-wish-empty">{{ interactive ? '点击选择 CiRCLE 想玩区域' : '未填写' }}</div>
                    </div>
                </div>

                <!-- Recessed Platinum Collection Tray -->
                <div class="ys-collection-tray">
                    <h3 class="ys-wish-subhead">想取得的收藏品</h3>
                    <div v-if="hasAnyCollection" class="ys-wish-collections">
                        <div v-if="draft.wishlist.trophy" class="ys-col-entry">
                            <mai-trophy-plate
                                :name="draft.wishlist.trophy.name"
                                :color="draft.wishlist.trophy.color"
                                size="lg"
                                block
                            />
                            <div class="ys-col-caption">
                                <span>{{ draft.wishlist.trophy.name }}</span>
                                <small>称号</small>
                            </div>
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
                    <div v-else class="ys-wish-empty">{{ interactive ? '可挑选称号、背景或头像' : '未填写' }}</div>
                </div>
            </div>

            <!-- Bottom Folio: Handwritten Letter + Target Rating & Target Plates -->
            <div class="ys-wish-bottom">
                <div class="ys-letter-slip">
                    <div class="ys-letter-head">
                        <h3 class="ys-wish-subhead">下版本寄语</h3>
                        <span class="ys-quote-glyph" aria-hidden="true">“</span>
                    </div>
                    <p v-if="draft.wishlist.message" class="ys-note-text">{{ draft.wishlist.message }}</p>
                    <p v-else class="ys-note-placeholder">{{ interactive ? '写下你对舞萌 DX2027 · CiRCLE 的期待与寄语…' : '愿新版本继续享受每一次拍打与相遇。' }}</p>
                </div>

                <div class="ys-target-panel">
                    <div class="ys-target-rating-block">
                        <div class="ys-target-ra-head">
                            <h3 class="ys-wish-subhead">下版本目标 Rating</h3>
                            <span v-if="targetDeltaLabel" class="ys-target-gap ys-num">{{ targetDeltaLabel }}</span>
                        </div>
                        <div class="ys-target-ra-body">
                            <mai-dx-rating-plate :rating="targetRatingVal" :width="238"/>
                            <div class="ys-target-metrics ys-num">
                                <div class="ys-target-metric">
                                    <small>当前</small>
                                    <b>{{ currentDisplayRating || '—' }}</b>
                                </div>
                                <div class="ys-target-metric">
                                    <small>差值</small>
                                    <b>{{ targetDiffNumberText }}</b>
                                </div>
                            </div>
                        </div>
                    </div>

                    <div class="ys-target-plates-block">
                        <h3 class="ys-wish-subhead">想取得的牌子</h3>
                        <div v-if="targetPlateItems.length > 0" class="ys-target-plates-row">
                            <div v-for="plate in targetPlateItems" :key="plate.key" class="ys-target-plate">
                                <img v-if="plate.image" :src="plate.image" :alt="plate.key" class="ys-target-plate-img"/>
                                <div v-else class="ys-plate-fallback is-light">{{ plate.key }}</div>
                                <span class="ys-target-plate-name">{{ plate.key }}</span>
                            </div>
                        </div>
                        <div v-else class="ys-wish-empty">{{ interactive ? '点击选择下版本目标牌子' : '未填写' }}</div>
                    </div>
                </div>
            </div>
        </section>

        <footer class="ys-footer">
            <span>舞萌DX 2026 版本总结</span>
            <span class="ys-num">MarisaBot</span>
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

const currentDisplayRating = computed(() => props.draft.timeline.endRating ?? (props.draft.player.currentRating || null))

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
    if (ratingDelta.value == null) return 'is-muted'
    if (ratingDelta.value > 0) return 'is-up'
    if (ratingDelta.value < 0) return 'is-down'
    return ''
})

const trendChart = computed(() => {
    const pts = props.draft.timeline.trendPoints ?? []
    if (pts.length < 2) return null
    const w = 640
    const h = 104
    const padX = 16
    const padY = 14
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
    const areaPath = `${linePath} L${coords[coords.length - 1].x.toFixed(1)},${h - 4} L${coords[0].x.toFixed(1)},${h - 4} Z`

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

const achievedPlateItems = computed(() =>
    (props.draft.achievedPlates ?? []).map(key => ({
        key,
        image: resolvePlateImage(key, props.allPlates),
    }))
)

const plateGridStyle = computed(() => {
    const count = achievedPlateItems.value.length
    if (count <= 3) {
        return {
            gridTemplateColumns: `repeat(${Math.max(count, 1)}, minmax(0, 250px))`,
            justifyContent: 'center',
        }
    }
    const cols = count === 4 ? 4 : 5
    return {gridTemplateColumns: `repeat(${cols}, minmax(0, 1fr))`}
})

const hasAnyCollection = computed(() =>
    Boolean(props.draft.wishlist.trophy || props.draft.wishlist.frame || props.draft.wishlist.icon)
)

const targetRatingVal = computed(() => props.draft.wishlist.targetRating ?? null)

const targetDiff = computed(() => {
    if (targetRatingVal.value == null || currentDisplayRating.value == null) return null
    return targetRatingVal.value - currentDisplayRating.value
})
const targetDiffNumberText = computed(() => {
    if (targetDiff.value == null) return '—'
    return targetDiff.value > 0 ? `+${targetDiff.value}` : targetDiff.value === 0 ? '已达成' : String(targetDiff.value)
})
const targetDeltaLabel = computed(() => {
    if (targetDiff.value == null) return ''
    return targetDiff.value > 0 ? `还需 +${targetDiff.value}` : '目标已达成'
})

const targetPlateItems = computed(() =>
    (props.draft.wishlist.targetPlates ?? []).map(key => ({
        key,
        image: resolvePlateImage(key, props.allPlates),
    }))
)

function diffColor(idx: number): string {
    return DIFF_COLORS[idx] ?? DIFF_COLORS[3]
}

function diffZh(idx: number): string {
    return DIFF_NAMES_ZH[idx] ?? DIFF_NAMES_ZH[3]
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
    --ground: #f2f4f9;
    --recess: #e8edf6;
    --ink: #14192b;
    --ink-2: #4e5874;
    --ink-3: #7c87a3;
    --rule: rgba(20, 25, 43, 0.1);
    --accent: #2e74e8;
    --obsidian: #121728;
    position: relative;
    width: 1080px;
    min-width: 1080px;
    background: var(--ground);
    color: var(--ink);
    font-family: 'Torus', 'PingFang SC', 'Hiragino Sans GB', 'Microsoft YaHei', 'Noto Sans SC', sans-serif;
    font-weight: 400;
    overflow: hidden;
    isolation: isolate;
}

.ys-num {
    font-family: 'Torus', 'PingFang SC', 'Microsoft YaHei', 'Noto Sans SC', sans-serif;
    font-variant-numeric: tabular-nums;
}

.ys-arcade-num {
    font-family: 'SEGA NewRodin', 'Torus', sans-serif;
    font-variant-numeric: tabular-nums;
}

.ys-prism-ambient {
    position: absolute;
    inset: 0;
    z-index: -1;
    pointer-events: none;
    background:
        radial-gradient(620px 380px at 6% 32%, rgba(64, 178, 240, 0.07), transparent 74%),
        radial-gradient(620px 420px at 94% 82%, rgba(226, 108, 172, 0.055), transparent 74%);
}

.ys-poster.is-interactive .ys-hero,
.ys-poster.is-interactive .ys-section,
.ys-poster.is-interactive .ys-gallery-band {
    cursor: pointer;
    transition: box-shadow 180ms cubic-bezier(0.22, 1, 0.36, 1);
}

.ys-poster.is-interactive .ys-hero:hover,
.ys-poster.is-interactive .ys-section:hover,
.ys-poster.is-interactive .ys-gallery-band:hover {
    box-shadow: inset 0 0 0 2px rgba(46, 116, 232, 0.42);
}

.ys-poster.is-interactive .is-active {
    box-shadow: inset 0 0 0 2.5px var(--accent);
}

/* Hero */
.ys-hero {
    position: relative;
    height: 484px;
    display: flex;
    flex-direction: column;
    justify-content: flex-end;
    overflow: hidden;
}

.ys-hero-art {
    position: absolute;
    inset: 0;
    z-index: 0;
}

.ys-hero-art :deep(img) {
    width: 100%;
    height: 100%;
    object-fit: cover;
    object-position: center 18%;
    display: block;
}

.ys-hero-veil {
    position: absolute;
    inset: 0;
    background: linear-gradient(
        180deg,
        rgba(20, 25, 43, 0.1) 0%,
        rgba(242, 244, 249, 0.02) 42%,
        rgba(242, 244, 249, 0.62) 74%,
        rgba(242, 244, 249, 0.96) 91%,
        #f2f4f9 100%
    );
}

.ys-hero-ring {
    position: absolute;
    right: -68px;
    bottom: -140px;
    width: 420px;
    height: 420px;
    z-index: 1;
    pointer-events: none;
}

.ys-hero-logo {
    position: absolute;
    top: 22px;
    right: 38px;
    width: 214px;
    height: auto;
    z-index: 2;
    filter: drop-shadow(0 8px 18px rgba(20, 25, 43, 0.26));
}

.ys-hero-horizon {
    position: relative;
    z-index: 2;
    display: flex;
    align-items: flex-end;
    justify-content: space-between;
    gap: 28px;
    padding: 0 54px 28px;
}

.ys-identity {
    display: flex;
    align-items: center;
    gap: 18px;
    min-width: 0;
    flex: 1;
}

.ys-avatar {
    width: 92px;
    height: 92px;
    border-radius: 18px;
    overflow: hidden;
    flex-shrink: 0;
    background: linear-gradient(135deg, #dce4f4, #f2f4f9);
    box-shadow: 0 0 0 3px rgba(255, 255, 255, 0.96), 0 14px 28px -12px rgba(20, 25, 43, 0.34);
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
    font-family: 'Torus', 'PingFang SC', 'Hiragino Sans GB', 'Microsoft YaHei', 'Noto Sans SC', sans-serif;
    font-size: 36px;
    font-weight: 700;
    color: #5b6990;
    background: linear-gradient(135deg, #e5edfb, #f1eaf9);
}

.ys-identity-meta {
    min-width: 0;
    display: flex;
    flex-direction: column;
    gap: 8px;
}

.ys-identity-top {
    display: flex;
    align-items: center;
    gap: 10px;
}

.ys-dan-badge {
    height: 34px;
    width: auto;
    object-fit: contain;
    filter: drop-shadow(0 2px 5px rgba(20, 25, 43, 0.2));
}

.ys-nickname-row {
    display: flex;
    align-items: center;
    gap: 14px;
    min-width: 0;
}

.ys-nickname {
    font-family: 'Torus', 'PingFang SC', 'Hiragino Sans GB', 'Microsoft YaHei', 'Noto Sans SC', sans-serif;
    font-size: 40px;
    font-weight: 700;
    line-height: 1.1;
    letter-spacing: -0.015em;
    color: var(--ink);
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
    text-shadow: 0 2px 14px rgba(255, 255, 255, 0.92);
}

.ys-equipped-plate {
    width: 196px;
    height: 32px;
    border-radius: 5px;
    overflow: hidden;
    flex-shrink: 0;
    box-shadow: 0 4px 12px -4px rgba(20, 25, 43, 0.34);
}

.ys-equipped-plate :deep(img) {
    width: 100%;
    height: 100%;
    object-fit: cover;
    display: block;
}

.ys-masthead {
    position: relative;
    text-align: right;
    flex-shrink: 0;
}

.ys-year-watermark {
    position: absolute;
    right: -4px;
    bottom: 26px;
    font-size: 98px;
    font-weight: 700;
    line-height: 0.85;
    letter-spacing: -0.04em;
    color: rgba(20, 25, 43, 0.055);
    pointer-events: none;
    user-select: none;
}

.ys-title {
    position: relative;
    margin: 0;
    font-family: 'Torus', 'PingFang SC', 'Hiragino Sans GB', 'Microsoft YaHei', 'Noto Sans SC', sans-serif;
    font-size: 38px;
    font-weight: 700;
    line-height: 1.14;
    letter-spacing: -0.01em;
    color: var(--ink);
}

.ys-title-meta {
    position: relative;
    margin-top: 6px;
    font-size: 17px;
    font-weight: 400;
    letter-spacing: 0.03em;
    color: var(--ink-2);
}

/* Section Headers — Quiet, Typographic, Crisp Weight Contrast */
.ys-section {
    padding: 38px 54px 46px;
}

.ys-highlights + .ys-wishlist {
    border-top: 1px solid var(--rule);
}

.ys-sec-head {
    display: flex;
    align-items: baseline;
    justify-content: space-between;
    padding-bottom: 14px;
    margin-bottom: 28px;
    border-bottom: 1px solid var(--rule);
}

.ys-sec-head.is-dark {
    border-bottom-color: rgba(255, 255, 255, 0.12);
}

.ys-sec-title {
    margin: 0;
    font-family: 'Torus', 'PingFang SC', 'Hiragino Sans GB', 'Microsoft YaHei', 'Noto Sans SC', sans-serif;
    font-size: 29px;
    font-weight: 700;
    letter-spacing: -0.01em;
    color: var(--ink);
}

.ys-sec-head.is-dark .ys-sec-title {
    color: #f3f6fc;
}

.ys-sec-caption {
    font-size: 17px;
    font-weight: 400;
    color: var(--ink-2);
}

/* Section: Chronicle */
.ys-chronicle-grid {
    display: grid;
    grid-template-columns: 248px 1fr;
    gap: 44px;
    align-items: center;
}

.ys-dial-panel {
    display: flex;
    justify-content: center;
}

.ys-dial-wrap {
    position: relative;
    width: 228px;
    height: 228px;
    display: flex;
    align-items: center;
    justify-content: center;
}

.ys-dial-svg {
    position: absolute;
    inset: 0;
    width: 100%;
    height: 100%;
}

.ys-dial-center {
    position: relative;
    z-index: 1;
    display: flex;
    flex-direction: column;
    align-items: center;
    text-align: center;
    gap: 4px;
}

.ys-dial-kicker {
    font-size: 16px;
    font-weight: 700;
    color: var(--ink-2);
}

.ys-dial-val {
    display: flex;
    align-items: baseline;
    gap: 3px;
    line-height: 1;
    color: var(--ink);
}

.ys-dial-val b {
    font-size: 58px;
    font-weight: 700;
    letter-spacing: -0.03em;
}

.ys-dial-val small {
    font-size: 18px;
    font-weight: 700;
    color: var(--ink-2);
}

.ys-dial-empty {
    font-size: 20px;
    font-weight: 700;
    color: var(--ink-3);
}

.ys-dial-sub {
    margin-top: 3px;
    font-size: 16px;
    font-weight: 400;
    color: var(--ink-2);
}

.ys-rating-stage {
    display: flex;
    flex-direction: column;
    gap: 20px;
}

.ys-rating-compare {
    display: grid;
    grid-template-columns: 1fr auto 1fr;
    align-items: center;
    gap: 18px;
}

.ys-rating-endpoint {
    display: flex;
    flex-direction: column;
    gap: 8px;
}

.ys-rating-endpoint.is-right {
    align-items: flex-end;
}

.ys-endpoint-meta {
    display: flex;
    align-items: baseline;
    gap: 10px;
}

.ys-endpoint-title {
    font-size: 18px;
    font-weight: 700;
    color: var(--ink);
}

.ys-endpoint-date {
    font-size: 16px;
    font-weight: 400;
    color: var(--ink-2);
}

.ys-rating-delta {
    display: flex;
    flex-direction: column;
    align-items: center;
    gap: 6px;
    padding-top: 20px;
    min-width: 104px;
}

.ys-delta-value {
    font-size: 38px;
    font-weight: 700;
    line-height: 1;
    letter-spacing: -0.02em;
}

.ys-delta-value.is-up { color: var(--accent); }
.ys-delta-value.is-down { color: #d64560; }
.ys-delta-value.is-muted { color: var(--ink-3); }

.ys-delta-rule {
    width: 68px;
    height: 2px;
    background: linear-gradient(90deg, rgba(46, 116, 232, 0.25), rgba(46, 116, 232, 0.85), rgba(217, 94, 162, 0.75));
}

.ys-delta-label {
    font-size: 16px;
    font-weight: 400;
    color: var(--ink-2);
}

.ys-trend-wrap {
    padding-top: 4px;
}

.ys-trend-svg {
    width: 100%;
    height: 92px;
    display: block;
}

.ys-trend-footer {
    margin-top: 6px;
    display: flex;
    justify-content: space-between;
    font-size: 16px;
    font-weight: 400;
    color: var(--ink-2);
}

.ys-spectrum-wrap {
    padding-top: 8px;
}

.ys-spectrum-bar {
    position: relative;
    height: 7px;
    border-radius: 4px;
    background: linear-gradient(90deg, #b8763e 0%, #a9b9cc 24%, #f0b31c 46%, #e7dab0 64%, #7fd2f2 80%, #e063a6 100%);
}

.ys-spectrum-pin {
    position: absolute;
    top: 50%;
    width: 14px;
    height: 14px;
    border-radius: 50%;
    transform: translate(-50%, -50%);
    border: 2.5px solid #fff;
    box-shadow: 0 2px 6px rgba(20, 25, 43, 0.35);
}

.ys-spectrum-pin.is-start { background: var(--accent); }
.ys-spectrum-pin.is-end { background: var(--ink); width: 16px; height: 16px; }

.ys-spectrum-ticks {
    margin-top: 8px;
    display: flex;
    justify-content: space-between;
    font-size: 16px;
    color: var(--ink-2);
}

/* Section: Highlight Tracks — Exhibition Plaque + Jewel Track Plate */
.ys-highlight-grid {
    display: grid;
    grid-template-columns: repeat(2, minmax(0, 1fr));
    gap: 28px 30px;
}

.ys-highlight-grid.is-single {
    grid-template-columns: minmax(0, 1fr);
}

.ys-track-entry {
    display: flex;
    flex-direction: column;
    gap: 10px;
    min-width: 0;
}

.ys-track-plaque {
    display: flex;
    align-items: baseline;
    gap: 10px;
    padding: 0 2px;
}

.ys-plaque-index {
    font-size: 16px;
    font-weight: 700;
    color: var(--ink-3);
    flex-shrink: 0;
}

.ys-plaque-tag {
    flex: 1;
    min-width: 0;
    font-size: 19px;
    font-weight: 700;
    color: var(--ink);
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

.ys-plaque-ds {
    flex-shrink: 0;
    display: inline-flex;
    align-items: center;
    gap: 6px;
    font-size: 17px;
    font-weight: 400;
    color: var(--ink-2);
}

.ys-diff-pip {
    width: 9px;
    height: 9px;
    border-radius: 50%;
    background: var(--diff, #9644dc);
}

.ys-plaque-ds b {
    color: var(--ink);
    font-weight: 700;
}

.ys-track-plate {
    position: relative;
    display: flex;
    align-items: center;
    gap: 16px;
    padding: 16px 18px;
    border-radius: 14px;
    background: #fff;
    border: 1px solid rgba(20, 25, 43, 0.08);
    overflow: hidden;
    isolation: isolate;
    box-shadow: 0 12px 28px -22px rgba(20, 25, 43, 0.35);
    transition: border-color 160ms ease-out;
}

.ys-track-entry.is-clickable:hover .ys-track-plate {
    border-color: var(--accent);
}

.ys-track-ambient {
    position: absolute;
    left: -24px;
    top: -24px;
    bottom: -24px;
    width: 210px;
    z-index: -2;
    filter: blur(28px) saturate(1.4);
    opacity: 0.24;
    pointer-events: none;
}

.ys-track-ambient :deep(img) {
    width: 100%;
    height: 100%;
    object-fit: cover;
}

.ys-track-wash {
    position: absolute;
    inset: 0;
    z-index: -1;
    background: linear-gradient(90deg, rgba(255, 255, 255, 0.48) 0%, rgba(255, 255, 255, 0.92) 42%, #ffffff 100%);
    pointer-events: none;
}

.ys-track-jacket {
    position: relative;
    width: 112px;
    height: 112px;
    border-radius: 10px;
    overflow: hidden;
    flex-shrink: 0;
    box-shadow: 0 0 0 2.5px var(--diff, #9644dc), 0 10px 20px -10px rgba(20, 25, 43, 0.42);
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
    height: 18px;
    width: auto;
    z-index: 2;
    filter: drop-shadow(0 1px 2px rgba(0, 0, 0, 0.45));
}

.ys-track-info {
    flex: 1;
    min-width: 0;
    display: flex;
    flex-direction: column;
    gap: 8px;
}

.ys-track-title {
    font-family: 'SEGA NewRodin', 'Microsoft YaHei', sans-serif;
    font-size: 22px;
    font-weight: 900;
    line-height: 1.2;
    color: var(--ink);
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

.ys-track-title.is-zh {
    font-family: 'PingFang SC', 'Hiragino Sans GB', 'Microsoft YaHei', 'Noto Sans SC', sans-serif;
    font-weight: 700;
}

.ys-track-ach-row {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 8px;
}

.ys-ach {
    display: inline-flex;
    align-items: baseline;
    line-height: 1;
    color: var(--ink);
}

.ys-ach-int {
    font-size: 36px;
    font-weight: 900;
    letter-spacing: -0.025em;
}

.ys-ach-frac {
    font-size: 21px;
    font-weight: 800;
    color: var(--ink-2);
}

.ys-rank-img {
    height: 36px;
    width: auto;
    object-fit: contain;
}

.ys-track-meta-row {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 8px;
}

.ys-track-badges {
    display: flex;
    align-items: center;
    gap: 5px;
}

.ys-badge-icon {
    height: 25px;
    width: auto;
    object-fit: contain;
}

.ys-dx-star {
    height: 21px;
    width: auto;
    object-fit: contain;
}

.ys-track-dx {
    font-size: 16px;
    font-weight: 400;
    color: var(--ink-2);
    display: flex;
    align-items: center;
    gap: 10px;
}

.ys-track-dx b {
    color: var(--ink);
    font-weight: 700;
}

.ys-track-pc {
    padding-left: 10px;
    border-left: 1px solid var(--rule);
    color: var(--ink-2);
}

.ys-track-empty {
    min-height: 168px;
    border: 1.5px dashed rgba(20, 25, 43, 0.2);
    border-radius: 14px;
    background: rgba(255, 255, 255, 0.45);
    display: flex;
    flex-direction: column;
    align-items: center;
    justify-content: center;
    gap: 8px;
    padding: 24px 16px;
    color: var(--ink-2);
    font-size: 18px;
    font-weight: 700;
}

.ys-empty-plus {
    width: 38px;
    height: 38px;
    border-radius: 50%;
    border: 1.5px solid rgba(20, 25, 43, 0.22);
    display: flex;
    align-items: center;
    justify-content: center;
    font-size: 22px;
    line-height: 1;
}

.ys-quiet-empty {
    padding: 24px 0;
    text-align: center;
    font-size: 18px;
    color: var(--ink-3);
}

/* Section: Obsidian Velvet Gallery Band */
.ys-gallery-band {
    position: relative;
    background: var(--obsidian);
    color: #f3f6fc;
    border-top: 1px solid rgba(255, 255, 255, 0.08);
    border-bottom: 1px solid rgba(255, 255, 255, 0.08);
    overflow: hidden;
}

.ys-gallery-omitted {
    margin: 0 54px;
    padding: 18px 24px;
    border-radius: 12px;
    border: 1.5px dashed rgba(20, 25, 43, 0.22);
    background: rgba(255, 255, 255, 0.55);
    text-align: center;
    font-size: 16px;
    font-weight: 700;
    color: var(--ink-2);
    cursor: pointer;
    transition: border-color 160ms ease-out;
}

.ys-gallery-omitted:hover,
.ys-gallery-omitted.is-active {
    border-color: var(--accent);
    color: var(--accent);
}

.ys-gallery-glint {
    position: absolute;
    inset: 0;
    pointer-events: none;
    background:
        radial-gradient(620px 240px at 50% 0%, rgba(110, 146, 255, 0.2), transparent 72%),
        linear-gradient(90deg, transparent 10%, rgba(124, 180, 255, 0.35) 50%, transparent 90%) top / 100% 1px no-repeat;
}

.ys-gallery-inner {
    position: relative;
    z-index: 1;
    padding: 40px 54px 48px;
}

.ys-plate-ledger {
    display: flex;
    align-items: baseline;
    gap: 22px;
    font-size: 18px;
    font-weight: 700;
    color: rgba(236, 241, 255, 0.94);
}

.ys-plate-ledger em {
    font-style: normal;
    font-weight: 400;
    color: rgba(186, 200, 232, 0.78);
    margin-right: 4px;
}

.ys-plate-grid {
    display: grid;
    gap: 22px 14px;
}

.ys-plate-item {
    display: flex;
    flex-direction: column;
    gap: 9px;
}

.ys-plate-frame {
    width: 100%;
    aspect-ratio: 720 / 116;
    border-radius: 6px;
    overflow: hidden;
    box-shadow: 0 12px 24px -8px rgba(0, 0, 0, 0.65), 0 0 0 1px rgba(255, 255, 255, 0.14);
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
    background: rgba(255, 255, 255, 0.08);
    color: #f3f6fc;
    font-size: 16px;
    font-weight: 800;
}

.ys-plate-fallback.is-light {
    aspect-ratio: 720 / 116;
    border-radius: 5px;
    background: #e4e9f2;
    color: var(--ink);
}

.ys-plate-name {
    font-size: 17px;
    font-weight: 700;
    color: rgba(238, 243, 255, 0.92);
    text-align: center;
}

/* Section: Asymmetric Next Version Wishlist */
.ys-wish-asymmetric {
    display: grid;
    grid-template-columns: 1.24fr 0.92fr;
    gap: 32px;
    align-items: start;
}

.ys-wish-left-stack {
    display: grid;
    grid-template-columns: 1.08fr 0.92fr;
    gap: 24px;
    min-width: 0;
}

.ys-wish-block {
    min-width: 0;
}

.ys-wish-subhead {
    margin: 0 0 18px;
    font-size: 20px;
    font-weight: 700;
    color: var(--ink);
}

.ys-wish-songs,
.ys-wish-areas {
    display: flex;
    flex-direction: column;
    gap: 18px;
}

.ys-wish-song {
    display: flex;
    align-items: center;
    gap: 13px;
    min-width: 0;
}

.ys-wish-cover {
    width: 66px;
    height: 66px;
    border-radius: 10px;
    overflow: hidden;
    flex-shrink: 0;
    box-shadow: 0 8px 16px -8px rgba(20, 25, 43, 0.34);
}

.ys-wish-cover :deep(img) {
    width: 100%;
    height: 100%;
    object-fit: cover;
    display: block;
}

.ys-wish-song-meta {
    flex: 1;
    min-width: 0;
}

.ys-wish-song-title {
    font-family: 'Torus', 'PingFang SC', 'Hiragino Sans GB', 'Microsoft YaHei', 'Noto Sans SC', sans-serif;
    font-size: 19px;
    font-weight: 700;
    color: var(--ink);
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

.ys-wish-song-sub {
    margin-top: 5px;
    display: flex;
    align-items: center;
    gap: 7px;
    font-size: 15px;
    font-weight: 400;
    color: var(--ink-2);
    white-space: nowrap;
}

.ys-diff-dot {
    width: 9px;
    height: 9px;
    border-radius: 50%;
    flex-shrink: 0;
}

.ys-sub-tag {
    font-weight: 700;
    color: var(--ink);
}

.ys-sub-id {
    color: var(--ink-3);
}

.ys-wish-area {
    display: flex;
    align-items: center;
    gap: 13px;
    min-width: 0;
}

/* Double-ring CiRCLE emblem for areas */
.ys-area-ring {
    width: 62px;
    height: 62px;
    border-radius: 50%;
    overflow: hidden;
    flex-shrink: 0;
    display: flex;
    align-items: center;
    justify-content: center;
    background: #fff;
    border: 2px solid rgba(46, 116, 232, 0.24);
    box-shadow: inset 0 0 0 3px #f2f4f9, 0 6px 14px -8px rgba(20, 25, 43, 0.24);
}

.ys-area-ring.has-icon {
    border: 2px solid #fff;
    box-shadow: 0 6px 14px -6px rgba(20, 25, 43, 0.28);
    background: transparent;
}

.ys-area-ring :deep(img) {
    width: 100%;
    height: 100%;
    object-fit: cover;
    display: block;
}

.ys-area-glyph {
    font-family: 'Torus', 'PingFang SC', 'Hiragino Sans GB', 'Microsoft YaHei', 'Noto Sans SC', sans-serif;
    font-size: 22px;
    font-weight: 700;
    color: #3c548a;
}

.ys-wish-area-meta {
    flex: 1;
    min-width: 0;
}

.ys-wish-area-name {
    font-size: 19px;
    font-weight: 700;
    color: var(--ink);
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

.ys-wish-area-sub {
    margin-top: 4px;
    display: flex;
    gap: 8px;
    font-size: 15px;
    font-weight: 400;
    color: var(--ink-2);
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

/* Recessed Platinum Display Tray for Collections */
.ys-collection-tray {
    background: var(--recess);
    border-radius: 14px;
    padding: 22px 22px 24px;
    min-width: 0;
}

.ys-wish-collections {
    display: flex;
    flex-direction: column;
    gap: 16px;
}

.ys-col-entry {
    display: flex;
    flex-direction: column;
    gap: 7px;
}

.ys-col-frame-preview {
    width: 100%;
    aspect-ratio: 2.38 / 1;
    border-radius: 8px;
    overflow: hidden;
    background: #dde3f0;
    box-shadow: 0 8px 18px -10px rgba(20, 25, 43, 0.35);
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
    gap: 8px;
    font-size: 17px;
    font-weight: 700;
    color: var(--ink);
}

.ys-col-caption span {
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

.ys-col-caption small {
    flex-shrink: 0;
    font-size: 15px;
    font-weight: 400;
    color: var(--ink-2);
}

.ys-col-icon-row {
    display: flex;
    align-items: center;
    gap: 14px;
}

.ys-col-icon-preview {
    width: 64px;
    height: 64px;
    border-radius: 12px;
    overflow: hidden;
    flex-shrink: 0;
    background: #dde3f0;
    box-shadow: 0 8px 16px -10px rgba(20, 25, 43, 0.32);
}

.ys-col-icon-preview :deep(img) {
    width: 100%;
    height: 100%;
    object-fit: cover;
    display: block;
}

.ys-col-icon-text {
    min-width: 0;
}

.ys-col-icon-name {
    font-size: 19px;
    font-weight: 700;
    color: var(--ink);
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

.ys-col-icon-kind {
    margin-top: 3px;
    font-size: 15px;
    color: var(--ink-2);
}

.ys-wish-empty {
    font-size: 16px;
    color: var(--ink-3);
    padding: 10px 0;
}

/* Bottom Folio: Silk-paper Handwritten Note + Target Panel */
.ys-wish-bottom {
    margin-top: 36px;
    padding-top: 34px;
    border-top: 1px solid var(--rule);
    display: grid;
    grid-template-columns: 1.06fr 1fr;
    gap: 40px;
    align-items: stretch;
}

.ys-letter-slip {
    background: #fbfaf7;
    border-radius: 12px;
    padding: 26px 28px 28px;
    box-shadow: inset 0 0 0 1px rgba(20, 25, 43, 0.06);
}

.ys-letter-head {
    display: flex;
    align-items: flex-start;
    justify-content: space-between;
    margin-bottom: 8px;
}

.ys-letter-head .ys-wish-subhead {
    margin-bottom: 0;
}

.ys-quote-glyph {
    font-family: Georgia, serif;
    font-size: 52px;
    line-height: 0.7;
    color: rgba(46, 116, 232, 0.22);
    user-select: none;
}

.ys-note-text {
    margin: 8px 0 0;
    max-width: 22em;
    font-family: 'LXGW WenKai', 'Kaiti SC', 'STKaiti', 'KaiTi', 'PingFang SC', 'Microsoft YaHei', serif;
    font-size: 25px;
    line-height: 1.78;
    color: #1c2236;
    white-space: pre-wrap;
    word-break: break-word;
}

.ys-note-placeholder {
    margin: 8px 0 0;
    font-family: 'LXGW WenKai', 'Kaiti SC', 'STKaiti', 'KaiTi', 'PingFang SC', 'Microsoft YaHei', serif;
    font-size: 22px;
    line-height: 1.78;
    color: var(--ink-3);
}

.ys-poster.is-interactive .ys-note-text,
.ys-poster.is-interactive .ys-note-placeholder {
    font-family: 'Kaiti SC', 'STKaiti', 'KaiTi', 'PingFang SC', 'Microsoft YaHei', serif;
}

.ys-target-panel {
    display: flex;
    flex-direction: column;
    justify-content: space-between;
    gap: 26px;
}

.ys-target-ra-head {
    display: flex;
    align-items: baseline;
    justify-content: space-between;
}

.ys-target-gap {
    font-size: 18px;
    font-weight: 700;
    color: var(--accent);
}

.ys-target-ra-body {
    display: flex;
    align-items: center;
    gap: 22px;
}

.ys-target-metrics {
    display: flex;
    gap: 22px;
}

.ys-target-metric {
    display: flex;
    flex-direction: column;
    gap: 3px;
}

.ys-target-metric small {
    font-size: 16px;
    font-weight: 400;
    color: var(--ink-2);
    font-family: 'PingFang SC', 'Hiragino Sans GB', 'Microsoft YaHei', 'Noto Sans SC', sans-serif;
}

.ys-target-metric b {
    font-size: 30px;
    font-weight: 700;
    color: var(--ink);
}

.ys-target-plates-row {
    display: grid;
    grid-template-columns: repeat(3, minmax(0, 1fr));
    gap: 12px;
}

.ys-target-plate {
    display: flex;
    flex-direction: column;
    gap: 7px;
}

.ys-target-plate-img {
    width: 100%;
    aspect-ratio: 720 / 116;
    object-fit: cover;
    border-radius: 5px;
    box-shadow: 0 5px 12px -4px rgba(20, 25, 43, 0.32);
    display: block;
}

.ys-target-plate-name {
    font-size: 16px;
    font-weight: 700;
    color: var(--ink-2);
    text-align: center;
}

/* Quiet Proper-Case Footer */
.ys-footer {
    display: flex;
    align-items: center;
    justify-content: space-between;
    padding: 20px 54px 28px;
    border-top: 1px solid var(--rule);
    font-size: 16px;
    font-weight: 400;
    color: var(--ink-2);
}
</style>
