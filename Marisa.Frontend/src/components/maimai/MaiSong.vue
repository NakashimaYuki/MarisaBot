<template>
    <div v-if="song" class="mai-song mai-card relative w-[1240px] overflow-hidden antialiased"
         :class="{ 'is-utage': isUtage }" :data-prestige="prestigeTier" :data-gate="gateKey" :style="rootStyle">
        <!-- 机台斜纹 + 难度主题色辉光 -->
        <div class="absolute inset-0 pointer-events-none stripe-layer"></div>
        <div class="absolute inset-0 pointer-events-none" :style="glowStyle"></div>
        <!-- 光束和切面共用左侧的局部坐标。下方留出双 DX SCORE 曲卡的延伸空间。 -->
        <svg v-if="prestigeTier === 'kaleidxscope'" class="crystal-light" :data-frame="frameId" aria-hidden="true"
             viewBox="0 0 144 820" preserveAspectRatio="xMinYMin slice" fill="none">
            <defs>
                <filter id="mai-focus" x="-30%" y="-30%" width="160%" height="160%">
                    <feGaussianBlur stdDeviation="1.3"/>
                </filter>
                <radialGradient id="mai-aura">
                    <stop stop-color="#9ba6eb" stop-opacity=".52"/>
                    <stop offset=".17" stop-color="var(--light)" stop-opacity=".52"/>
                    <stop offset=".49" stop-color="var(--gate)" stop-opacity=".23"/>
                    <stop offset="1" stop-color="#826bff" stop-opacity="0"/>
                </radialGradient>
                <radialGradient id="mai-bokeh">
                    <stop stop-color="var(--light)" stop-opacity=".75"/>
                    <stop offset=".32" stop-color="var(--light)" stop-opacity="0"/>
                </radialGradient>
                <!-- 同一入射点的光色随传播距离逐渐分开。 -->
                <g id="mai-beam" filter="url(#mai-soft)">
                    <path d="M0 0 -44 390 -12 390Z" fill="#ff58d6" opacity=".15"/>
                    <path d="M0 0 -27 390 24 390Z" fill="#8a6cff" opacity=".3"/>
                    <path d="M0 0 8 390 31 390Z" fill="#4bf6ff" opacity=".26"/>
                    <path d="M0 0 3 390 11 390Z" fill="#ffe9ad" opacity=".32"/>
                </g>
                <linearGradient id="mai-glass">
                    <stop stop-color="#060923" stop-opacity="0"/>
                    <stop offset=".29" stop-color="#060729" stop-opacity=".64"/>
                    <stop offset=".72" stop-color="#4746b5" stop-opacity=".16"/>
                    <stop offset=".92" stop-color="var(--light)" stop-opacity=".2"/>
                    <stop offset="1" stop-color="#81a5da" stop-opacity=".24"/>
                </linearGradient>
                <linearGradient id="mai-chamfer">
                    <stop stop-color="#669cc9" stop-opacity=".26"/>
                    <stop offset=".23" stop-color="#635eff" stop-opacity=".49"/>
                    <stop offset=".72" stop-color="#170f45" stop-opacity=".74"/>
                    <stop offset="1" stop-color="#fa7bdf" stop-opacity=".25"/>
                </linearGradient>
                <linearGradient id="mai-edge" gradientUnits="userSpaceOnUse" x2="0" y2="440">
                    <stop stop-color="#50faff" stop-opacity="0"/>
                    <stop offset=".29" stop-color="var(--light)" stop-opacity=".23"/>
                    <stop offset=".48" stop-color="#80b6df" stop-opacity=".28"/>
                    <stop offset=".55" stop-color="#a39ae5" stop-opacity=".3"/>
                    <stop offset=".69" stop-color="#a596ff" stop-opacity=".36"/>
                    <stop offset="1" stop-color="#fa89ff" stop-opacity="0"/>
                </linearGradient>
                <!-- 沿局部 y 轴抛光，仅迎光的棱有高光，背面保留暗部。 -->
                <g id="mai-slab" opacity=".4">
                    <path d="M0 0V440H-88V0Z" fill="url(#mai-glass)"/>
                    <path d="M0 0V440H42Z" fill="#03051c" opacity=".48"/>
                    <path d="M0 0V440H10L4 0Z" fill="url(#mai-chamfer)"/>
                    <path d="M-1 0 -2 440" stroke="#4bf6ff" stroke-opacity=".32"/>
                    <path d="M4 0 10 440" stroke="#ff58d6" stroke-opacity=".23"/>
                    <path d="M0 0V440" stroke="url(#mai-edge)" stroke-width="1.1"/>
                </g>
                <g id="mai-caustic" opacity=".32">
                    <ellipse rx="99" ry="35" fill="url(#mai-aura)" opacity=".64"/>
                    <path d="M-98 12C-22 -32 -19 25 76 -12Q8 19 -32 5T-98 12" fill="var(--light)" filter="url(#mai-soft)"/>
                    <path d="M-79 4C-25 -19 -18 26 88 -16C-25 21 -27 -21 -79 4" fill="#928dd7" filter="url(#mai-focus)"/>
                    <path d="M-67 5C-20 -18 -24 29 64 -6C-30 27 -20 -21 -67 5" fill="url(#mai-aura)"/>
                </g>
            </defs>

            <g class="dispersion">
                <use href="#mai-beam" transform="translate(149 31) rotate(29)"/>
                <use href="#mai-beam" transform="translate(157 71) rotate(20) scale(.56 1.22)" opacity=".69"/>
                <use href="#mai-beam" transform="translate(234 325) rotate(48)" opacity=".76"/>
            </g>
            <use href="#mai-slab" transform="translate(125 34) rotate(21) scale(1 1.12)"/>
            <use href="#mai-slab" transform="translate(-72 190) rotate(-19) scale(-.85 1.48)" opacity=".63"/>
            <use href="#mai-slab" transform="translate(238 378) rotate(59) scale(-1.18 1)"/>
            <g class="dispersion">
                <use href="#mai-caustic" transform="translate(53 232) rotate(-60) scale(1.2 .83)"/>
                <use href="#mai-caustic" transform="translate(51 491) rotate(-28)"/>
                <use href="#mai-caustic" transform="translate(82 551) rotate(15) scale(1.06 .82)" opacity=".76"/>
                <path d="M-18 609Q33 487 163 540C48 502 9 573 -18 609" fill="url(#mai-aura)" filter="url(#mai-focus)" opacity=".4"/>
                <ellipse cx="82" cy="166" rx="85" ry="127" fill="url(#mai-aura)" opacity=".42"/>
                <ellipse cx="30" cy="584" rx="71" ry="133" fill="url(#mai-aura)" opacity=".5"/>
                <g fill="url(#mai-bokeh)">
                    <circle cx="25" cy="169" r="8" opacity=".12"/>
                    <circle cx="74" cy="312" r="12" opacity=".075"/>
                    <circle cx="33" cy="433" r="4.5" opacity=".32"/>
                    <circle cx="15" cy="550" r="10" opacity=".12"/>
                    <circle cx="74" cy="616" r="6" opacity=".16"/>
                    <circle cx="32" cy="676" r="11" opacity=".08"/>
                </g>
                <g fill="#f0ffff" opacity=".35">
                    <circle cx="68" cy="132" r="1.1"/>
                    <circle cx="22" cy="191" r=".7"/>
                    <circle cx="52" cy="278" r="1.35"/>
                    <circle cx="61" cy="286" r=".7"/>
                    <circle cx="12" cy="367" r=".8"/>
                    <circle cx="67" cy="414" r="1.15"/>
                    <circle cx="21" cy="467" r=".65"/>
                    <circle cx="70" cy="517" r="1.4"/>
                    <circle cx="48" cy="581" r=".85"/>
                    <circle cx="66" cy="662" r=".75"/>
                </g>
            </g>
        </svg>
        <div v-if="gateKey" class="reward-hero" :data-frame="frameId" aria-hidden="true">
            <svg v-if="frameId === 550302" class="blackbox-glass" viewBox="0 0 1080 452">
                <defs>
                    <!-- 原画的灰墙有颗粒。仅将暗部转为不透明度，再从同一轮廓提取两级内反光。 -->
                    <filter id="mai-invert" color-interpolation-filters="sRGB">
                        <feColorMatrix values="0 0 0 0 1
                                               0 0 0 0 1
                                               0 0 0 0 1
                                               -.6 -2 -.2 0 1.2"/>
                    </filter>
                    <mask id="mai-figure" mask-type="alpha">
                        <image :href="heroSrc" width="1080" height="452" filter="url(#mai-invert)"/>
                    </mask>
                    <filter id="mai-polish">
                        <feGaussianBlur in="SourceAlpha" stdDeviation="1.6" result="fine"/>
                        <feComposite in="SourceAlpha" in2="fine" operator="arithmetic" k2="3" k3="-3" result="rim"/>
                        <feGaussianBlur in="SourceAlpha" stdDeviation="10" result="soft"/>
                        <feComposite in="SourceAlpha" in2="soft" operator="arithmetic" k2=".76" k3="-.76"/>
                        <feComposite in2="rim" operator="over"/>
                    </filter>
                    <mask id="mai-refraction" mask-type="alpha">
                        <g filter="url(#mai-polish)">
                            <rect width="1080" height="452" mask="url(#mai-figure)"/>
                        </g>
                    </mask>
                    <linearGradient id="mai-platinum" x1="0" y1="0" x2="1" y2=".64">
                        <stop offset=".46" stop-color="#101126"/>
                        <stop offset=".55" stop-color="#4b5e83"/>
                        <stop offset=".605" stop-color="#202344"/>
                        <stop offset=".68" stop-color="#111229"/>
                        <stop offset=".76" stop-color="#42406a"/>
                        <stop offset=".78" stop-color="#687498"/>
                        <stop offset=".81" stop-color="#303955"/>
                        <stop offset=".9" stop-color="#12152b"/>
                        <stop offset="1" stop-color="#546388"/>
                    </linearGradient>
                    <linearGradient id="mai-opal" gradientUnits="userSpaceOnUse" x1="698" y1="35" x2="1040" y2="186">
                        <stop stop-color="#80eaff"/>
                        <stop offset=".23" stop-color="#f7faff"/>
                        <stop offset=".39" stop-color="#a392ff"/>
                        <stop offset=".57" stop-color="#eedaff"/>
                        <stop offset=".74" stop-color="#77e8ff"/>
                        <stop offset=".9" stop-color="#fffaff"/>
                        <stop offset="1" stop-color="#a699ff"/>
                    </linearGradient>
                </defs>
                <rect width="1080" height="452" fill="url(#mai-platinum)" mask="url(#mai-figure)"/>
                <rect width="1080" height="452" fill="url(#mai-opal)" mask="url(#mai-refraction)"/>
            </svg>
            <img v-else :src="heroSrc" width="1080" height="452" alt="">
        </div>

        <div class="relative overflow-clip px-12 pt-10 pb-8">
            <!-- ── 顶栏：版本 logo → 类型章 → NEW → BPM → genre → ID ── -->
            <header ref="headerEl" class="flex items-center gap-3 mr-[44px]">
                <img :src="versionLogo" :alt="song.From" :style="logoStyle"
                     class="h-[68px] shrink-0 drop-shadow-[0_3px_8px_rgba(0,0,0,0.4)]">
                <div class="flex-1"></div>
                <div class="flex items-center gap-3 shrink-0">
                    <img :src="typeBadge" :alt="song.Type"
                         class="h-11 drop-shadow-[0_3px_8px_rgba(0,0,0,0.4)]">
                    <span v-if="song.IsNew" class="new-chip">NEW</span>
                </div>
                <div class="bpm-pill shrink-0">
                    <svg class="w-[20px] h-[20px] translate-y-[1.5px]" viewBox="0 0 24 24" fill="none" aria-label="BPM">
                        <path d="M9.4 3h5.2c.5 0 .9.33 1 .8l3.1 14.6c.13.62-.34 1.2-1 1.2H6.3c-.66 0-1.13-.58-1-1.2L8.4 3.8c.1-.47.5-.8 1-.8z"
                              stroke="currentColor" stroke-width="1.9" stroke-linejoin="round"/>
                        <path d="M12 15.2 17.6 5.6" stroke="currentColor" stroke-width="1.9" stroke-linecap="round"/>
                        <circle cx="12" cy="15.6" r="1.5" fill="currentColor"/>
                    </svg>
                    <span class="bpm-num tabular-nums">{{ song.Bpm }}</span>
                </div>
                <span class="meta-chip shrink-0" :style="{ fontSize: genreFs + 'px' }">{{ genreDisplay }}</span>
                <div class="id-pill tabular-nums shrink-0">ID {{ song.Id }}</div>
            </header>

            <div v-if="prestigeTier" class="prestige-bar ml-[44px] mr-[44px]">
                <span class="prestige-emblem">
                    <template v-if="prestigeTier === 'pandora_boxxx'">
                        <!-- 徽章的中灰底为不透明像素，按亮度分离杯、月桂和浮雕高光。 -->
                        <svg width="0" height="0" class="absolute" aria-hidden="true">
                            <filter id="mai-gilt" color-interpolation-filters="sRGB">
                                <feColorMatrix values="2.2 0 0 0 -.45
                                                       1.9 0 0 0 -.4
                                                       1.9 0 0 0 -.64
                                                       5 0 0 0 -2.4"/>
                            </filter>
                        </svg>
                        <img class="prestige-crest" src="/assets/maimai/prestige/UI_KLD_ChangeScreen_pandora_icon.png" alt="">
                    </template>
                    <svg v-else-if="prestigeTier === 'tsunagite'" class="prestige-crest" viewBox="0 0 44 44"
                         fill="none" stroke-linejoin="round" aria-hidden="true">
                        <defs>
                            <linearGradient id="mai-crown" x2="1" y2=".32">
                                <stop stop-color="#55eaff"/>
                                <stop offset=".45" stop-color="#f4ffff"/>
                                <stop offset=".72" stop-color="#c4c3ff"/>
                                <stop offset="1" stop-color="#ff85dc"/>
                            </linearGradient>
                        </defs>
                        <path d="M5 12 15 19 22 6 29 19 39 12 34 29 22 36 10 29Z"
                              stroke="url(#mai-crown)" stroke-width="2"/>
                        <path d="M5 12 22 26 39 12 34 24 22 31 10 24Z" fill="url(#mai-crown)"/>
                        <path d="M22 6 26 18 22 23 18 18Z" fill="#edffff"/>
                        <path d="M22 6V23L26 18Z" fill="#8ea0ff"/>
                        <path d="M9 32 22 39 35 32" stroke="url(#mai-crown)" stroke-width="1.5"/>
                    </svg>
                    <img v-else class="prestige-crest" alt="" :src="gateKey
                        ? `/assets/maimai/prestige/UI_Icon_${iconId}.png`
                        : '/assets/maimai/prestige/UI_CHS_Icon_PerfectChallenge.png'">
                    {{ prestigeLabel }}
                </span>
                <span v-if="gateKey" class="gate-tag">{{ gateLabel }}</span>
                <span v-else-if="song.Prestige?.AreaName" class="area-tag">{{ song.Prestige.AreaName }}</span>
                <span v-if="dedication" class="dedication">{{ dedication }}</span>
                <span class="prestige-rule" aria-hidden="true"></span>
            </div>

            <!-- ── 标题 + 曲师 ── -->
            <h1 ref="titleEl" class="mai-song-title w-[1000px] ml-[44px] !mt-[13px]"
                :style="{ fontSize: titleSize + 'px' }">{{ song.Title }}</h1>
            <div class="artist-line w-[1000px] ml-[44px] mt-[28px]">{{ song.Artist }}</div>

            <!-- ── 双列：左 曲绘+DX 分栏 / 右 谱面信息；左右对称 92px ── -->
            <div class="flex gap-7 mt-[26px] ml-[44px] mr-[44px]">
                <div class="left-col w-[452px] shrink-0 flex flex-col gap-7" :style="{ zoom: leftZoom }">
                    <div class="cover-frame self-start">
                        <img :src="coverSrc" @error="OnCoverError" alt=""
                             class="block w-[440px] h-[440px] object-cover rounded-[24px]">
                        <!-- 光心贴住半径 28px 的抛光圆弧，两道主反射各自沿切线延伸。 -->
                        <svg v-if="gateKey" class="bezel-light" viewBox="0 0 452 452" aria-hidden="true">
                            <defs>
                                <filter id="mai-soft" x="-40%" y="-40%" width="180%" height="180%">
                                    <feGaussianBlur stdDeviation="5"/>
                                </filter>
                                <linearGradient id="mai-flare">
                                    <stop stop-color="var(--glint-left, #8a6cff)" stop-opacity="0"/>
                                    <stop offset=".27" stop-color="var(--glint-left, #4bf6ff)" stop-opacity=".75"/>
                                    <stop offset=".47" stop-color="white"/>
                                    <stop offset=".55" stop-color="white"/>
                                    <stop offset=".77" stop-color="var(--glint-pearl, #acf9ff)" stop-opacity=".6"/>
                                    <stop offset="1" stop-color="var(--glint-left, #8a6cff)" stop-opacity="0"/>
                                </linearGradient>
                                <linearGradient id="mai-return">
                                    <stop stop-color="var(--glint-right)" stop-opacity="0"/>
                                    <stop offset=".28" stop-color="var(--glint-right)"/>
                                    <stop offset=".5" stop-color="#fff9eb"/>
                                    <stop offset=".68" stop-color="var(--glint-right)"/>
                                    <stop offset=".84" stop-color="var(--glint-end)" stop-opacity=".68"/>
                                    <stop offset="1" stop-color="var(--glint-end)" stop-opacity="0"/>
                                </linearGradient>
                                <radialGradient id="mai-pin">
                                    <stop stop-color="white"/>
                                    <stop offset=".06" stop-color="white"/>
                                    <stop offset=".13" stop-color="var(--glint-pearl, #f3ffff)" stop-opacity=".78"/>
                                    <stop offset=".35" stop-color="var(--glint-pearl, #dcfdff)" stop-opacity=".21"/>
                                    <stop offset=".65" stop-color="var(--glint-pearl, #def2ff)" stop-opacity=".055"/>
                                    <stop offset="1" stop-color="white" stop-opacity="0"/>
                                </radialGradient>
                                <g id="mai-reflection">
                                    <circle r="25" fill="url(#mai-pin)"/>
                                    <ellipse rx="57" ry="3.5" fill="url(#mai-pin)" opacity=".75"/>
                                    <path d="M-80 0 -6 -.55H7L80 0 7 .55H-6Z"/>
                                    <path d="M0 -16 .4 0 0 16 -.4 0Z" fill="white" opacity=".58"/>
                                </g>
                            </defs>
                            <g transform="translate(21 3.5) rotate(-18)">
                                <circle r="13" fill="var(--glint-left, #4bf6ff)" opacity=".26" filter="url(#mai-soft)"/>
                                <use href="#mai-reflection" fill="url(#mai-flare)"/>
                            </g>
                            <g transform="translate(437 446) rotate(-32)">
                                <circle r="10" fill="var(--glint-right, #ffb460)" opacity=".26" filter="url(#mai-soft)"/>
                                <use href="#mai-reflection" transform="scale(.58 .84)" opacity=".93"
                                     :fill="prestigeTier === 'kaleidxscope' ? 'url(#mai-flare)' : 'url(#mai-return)'"/>
                            </g>
                        </svg>
                    </div>
                    <div v-if="starInfos.length" class="flex flex-col gap-3 w-full">
                        <div v-for="info in starInfos" :key="info.name" class="star-block mai-accent-rail" :style="starBlockStyle(info.idx)">
                            <!-- 头部定宽：MASTER / Re:MASTER 两栏的星星列对齐 -->
                            <div class="shrink-0 w-[126px]">
                                <div class="star-head-title">DX SCORE</div>
                                <div class="star-head-sub">{{ info.name }} 谱面</div>
                                <div class="star-head-max tabular-nums">MAX {{ info.maxDx }}</div>
                            </div>
                            <div v-for="(cell, i) in info.cells" :key="i" class="star-cell">
                                <img :src="`/assets/maimai/pic/music_icon_dxstar_${i + 1}.png`"
                                     alt="" class="star-icon drop-shadow-[0_2px_5px_rgba(0,0,0,0.35)]">
                                <div class="star-thresh tabular-nums">{{ cell.threshold }}</div>
                                <div class="star-delta tabular-nums">{{ cell.delta }}</div>
                            </div>
                        </div>
                    </div>
                </div>

            <!-- ── 谱面信息（右列；zoom 整体缩放，内部保持 624 设计宽度） ── -->
            <section class="right-col flex-1 min-w-0" :style="{ zoom: rightZoom }">
                <div class="flex items-center gap-4 h-[44px] mb-[14px]" :class="{ 'chart-header': prestigeTier }">
                    <span class="section-tag shrink-0 whitespace-nowrap"
                          :style="prestigeTier ? undefined : { background: theme.main, color: theme.onMain }">谱面信息</span>
                    <span class="font-rodin text-[20px] tracking-[0.25em] shrink-0 whitespace-nowrap text-white/85">CHART DATA</span>
                    <div class="flex-1 h-[2px] rounded-full bg-white/25"></div>
                    <span class="font-torus font-bold text-[18px] tracking-[0.2em] shrink-0 whitespace-nowrap text-white/80">
                        {{ isUtage ? 'U·TA·GE' : song.Charts.length + ' CHARTS' }}
                    </span>
                </div>

                <div class="flex flex-col gap-[10px]">
                    <div v-for="(chart, i) in song.Charts" :key="i"
                         class="chart-row mai-accent-rail h-[144px] rounded-[10px] overflow-hidden"
                         :style="rowStyle(i)">
                        <!-- 行头双层 chip：难度名（难度色）+ 等级（向白混色提亮层；定数已移到徽章） -->
                        <div class="flex items-stretch">
                            <div class="diff-chip-long shrink-0" :style="{ color: !isUtage && i === 4 ? '#4a1d78' : '#fff' }">
                                <span class="chip-name-seg"
                                      :style="{ background: rowColor(i), fontFamily: isUtage ? `'Microsoft YaHei', sans-serif` : undefined }">
                                    {{ isUtage ? '宴' : DIFF_NAMES[i] }}</span>
                                <span class="chip-lv-seg tabular-nums"
                                      :style="{ background: lighten(rowColor(i), 0.16), color: !isUtage && i === 4 ? '#4a1d78' : '#fff', width: chipLvWidth }">
                                    {{ chart.Level }}</span>
                            </div>
                            <!-- 谱师名义：行右上角；无谱师（- / N/A / 空，常见于 BASIC/ADVANCED）统一显示淡化的 N/A -->
                            <div class="flex items-center ml-auto pr-[14px] mt-[-2px] min-w-0">
                                <div class="font-rodin leading-tight whitespace-nowrap truncate max-w-[360px]"
                                     :class="hasCharter(chart.Charter) ? 'text-white' : 'text-white/70'"
                                     :style="charterStyle(charterText(chart.Charter), 320, 22, 14)">
                                    {{ charterText(chart.Charter) }}
                                </div>
                            </div>
                        </div>
                        <!-- 定数徽章：行右下，难度色描边 + 霓虹光晕（宴谱无定数则显示等级） -->
                        <div class="lv-badge" :style="lvBadgeStyle(i)">{{ isUtage ? chart.Level : chart.Constant.toFixed(1) }}</div>
                        <!-- 物量区：在行头横条下界到行下界之间垂直居中 -->
                        <div class="absolute left-[12px] right-[10px] top-[38px] bottom-0 flex items-center pr-[106px] pl-[4px]">
                        <div class="flex items-end w-full">
                            <div v-for="(label, k) in noteLabels(chart)" :key="label"
                                 class="note-cell" :class="{ 'note-cell--break': label === 'BREAK' }">
                                <div class="note-label" :style="{ color: noteColors[label] }">{{ label }}</div>
                                <div class="note-value">{{ chart.Notes[k] }}</div>
                                <div v-if="label === 'BREAK'" class="note-loss tabular-nums">
                                    50<span class="label-cjk">落</span>-{{ break50Loss(chart) }}
                                </div>
                                <div v-else class="note-loss tabular-nums">-{{ noteLoss(chart, label) }}</div>
                            </div>
                            <div class="sep-line"></div>
                            <div class="note-cell">
                                <div class="note-label text-white/90">COMBO</div>
                                <div class="note-value">{{ totalCombo(chart) }}</div>
                                <div class="note-loss opacity-0">-</div>
                            </div>
                            <div class="sep-line"></div>
                            <div class="note-cell">
                                <div class="note-label text-white/90">MAX DX</div>
                                <div class="note-value">{{ chart.MaxDx }}</div>
                                <div class="note-loss opacity-0">-</div>
                            </div>
                        </div>
                        </div>
                    </div>
                </div>

            </section>
            </div>

            <footer class="mt-6 ml-[44px]">
                <span class="footer-text">MARISA BOT · {{ prestigeLabel || 'SONG' }}</span>
            </footer>
        </div>
    </div>
</template>

<script setup lang="ts">
import {computed, nextTick, ref, watch, watchEffect} from 'vue'
import axios from 'axios'
import {useRoute} from 'vue-router'
import {context_get} from '@/GlobalVars'
import {
    DIFF_NAMES, DIFF_COLORS, UTAGE, isUtageId, themeMainOf, genreDisplayOf,
    VERSION_CODE, LOGO_BBOX_LEFT, versionLogoSrc, typeBadgeSrc,
    coverSrcOf, COVER_FALLBACK, bgKeyOf, cardBackground,
} from '@/components/maimai/utils/song_card'

interface Chart {
    Level: string
    Constant: number
    Charter: string
    Notes: number[]
    MaxDx: number
}

const prismReward = {gate: 'prism', frame: 550305, icon: 559505} as const
const demoRewards = [
    prismReward,
    {gate: 'blue',   frame: 500102, icon: 509502},
    {gate: 'white',  frame: 500202, icon: 509503},
    {gate: 'purple', frame: 500302, icon: 509504},
    {gate: 'black',  frame: 500402, icon: 509505},
    {gate: 'yellow', frame: 550102, icon: 559501},
    {gate: 'red',    frame: 550202, icon: 559502},
    {gate: 'prism',  frame: 550302, icon: 559503},
    {gate: 'prism',  frame: 550303, icon: 559504},
    {gate: 'prism',  frame: 550307, icon: 559505},
] as const
const pandoraGateLabels = {
    pandora_green:    'GreeN',
    pandora_blue:     'Blue',
    pandora_pink:     'PiNK',
    pandora_murasaki: 'MURASAKi',
    pandora_milk:     'MiLK',
    pandora_orange:   'ORANGE',
    pandora_last:     'FiNALE',
} as const
type PandoraGate = keyof typeof pandoraGateLabels
type KaleidxscopeGate = typeof demoRewards[number]['gate']
type GateKey = KaleidxscopeGate | PandoraGate | 'pandora' | 'kop5'

const prestigeLabels = {
    perfect_challenge: 'PERFECT CHALLENGE',
    kaleidxscope: 'KALEIDXSCOPE',
    pandora_boxxx: 'PANDORA BOXXX',
    tsunagite: 'KING OF PERFORMAI',
} as const

interface SongPrestige {
    Tier: keyof typeof prestigeLabels
    AreaName: string | null
    GateKey: GateKey | null
    FrameId: number | null
    IconId: number | null
}

interface Song {
    Id: number
    Title: string
    Type: 'DX' | 'SD'
    Artist: string
    Genre: string
    Bpm: number
    From: string
    IsNew: boolean
    Charts: Chart[]
    Prestige?: SongPrestige | null
}

// 难度深色（描边/阴影用），main 色沿用公用 DIFF_COLORS
const DIFF_DEEP = ['#2f9e12', '#c77f00', '#e02b3a', '#9a2dbb', '#8e4ed1']
const DIFF = DIFF_NAMES.map((name, i) => ({name, main: DIFF_COLORS[i], deep: DIFF_DEEP[i]}))

const route = useRoute()
const song  = ref<Song | null>(null)

// 预览沿用本地 SongInfo.json 的谱面，避免载入完整曲库。
function demoChart(Level: string, Constant: number, Notes: number[], Charter = 'N/A'): Chart {
    return {Level, Constant, Notes, Charter, MaxDx: Notes.reduce((a, b) => a + b, 0) * 3}
}

// 预览只接受已收录的素材编号。单独指定奖励框时，自动带出配套课程徽章。
function demoPrestige(defaultGate: KaleidxscopeGate): SongPrestige {
    const {gate, frame, icon} = route.query
    const selected = demoRewards.find(r => r.gate === gate) ?? demoRewards.find(r => r.gate === defaultGate)!
    const reward = demoRewards.find(r => String(r.frame) === frame) ?? selected
    return {
        Tier: 'kaleidxscope', AreaName: 'KALEIDXSCOPE', GateKey: selected.gate,
        FrameId: reward.frame, IconId: demoRewards.find(r => String(r.icon) === icon)?.icon ?? reward.icon,
    }
}

function demoPandora(): Song {
    const frames: Array<Omit<Song, 'Type' | 'Genre' | 'From' | 'IsNew' | 'Prestige'> & {FrameId: number; GateKey: PandoraGate}> = [
        {
            FrameId: 250717, GateKey: 'pandora_last', Id: 834, Title: 'PANDORA PARADOXXX', Artist: '削除', Bpm: 150,
            Charts: [
                demoChart('7+', 7.7, [257, 29, 15, 6]),
                demoChart('11', 11.5, [482, 63, 10, 13]),
                demoChart('13+', 13.9, [613, 72, 121, 49], '譜面-100号'),
                demoChart('14+', 14.9, [1017, 98, 117, 77], 'PANDORA BOXXX'),
                demoChart('15', 15, [1165, 72, 90, 15], 'PANDORA PARADOXXX'),
            ],
        },
        {
            FrameId: 250715, GateKey: 'pandora_orange', Id: 833, Title: 'the EmpErroR', Artist: 'sasakure.UK', Bpm: 240,
            Charts: [
                demoChart('5', 5, [185, 17, 8, 3]),
                demoChart('10+', 10.6, [476, 35, 18, 4]),
                demoChart('13', 13.4, [657, 88, 48, 19], 'すきやき奉行'),
                demoChart('14+', 14.8, [938, 35, 62, 22], '小鳥遊さん'),
                demoChart('14+', 14.9, [836, 104, 102, 15], '-ZONE- SaFaRi'),
            ],
        },
        {
            FrameId: 825, GateKey: 'pandora_milk', Id: 825, Title: '雷切-RAIKIRI-', Artist: 'kanone', Bpm: 165,
            Charts: [
                demoChart('7', 7, [257, 13, 14, 17]),
                demoChart('9', 9.3, [304, 64, 23, 16]),
                demoChart('12+', 12.8, [496, 47, 73, 54], 'サファ太'),
                demoChart('14+', 14.6, [1053, 13, 85, 39], '某S氏'),
                demoChart('14+', 14.8, [1007, 43, 71, 46], 'Phoenix'),
            ],
        },
        {
            FrameId: 250713, GateKey: 'pandora_murasaki', Id: 820, Title: 'FFT', Artist: 'cybermiso', Bpm: 180,
            Charts: [
                demoChart('7', 7, [215, 23, 14, 8]),
                demoChart('9', 9.5, [282, 68, 18, 15]),
                demoChart('12+', 12.7, [189, 143, 53, 22], 'サファ太'),
                demoChart('14', 14, [580, 61, 173, 35], 'safaTAmago'),
                demoChart('14', 14.5, [711, 63, 155, 18], 'JAQ'),
            ],
        },
        {
            FrameId: 250712, GateKey: 'pandora_pink', Id: 812, Title: 'Alea jacta est!', Artist: 'BlackY fused with WAiKURO', Bpm: 162,
            Charts: [
                demoChart('7', 7, [313, 16, 4, 8]),
                demoChart('9+', 9.6, [375, 27, 35, 32]),
                demoChart('12+', 12.9, [540, 74, 82, 45], 'サファ太'),
                demoChart('14', 14.4, [793, 51, 82, 84], '“Carpe diem” ＊ HAN∀BI'),
                demoChart('14+', 14.8, [906, 83, 77, 71], '小鳥遊さん fused with Phoenix'),
            ],
        },
        {
            FrameId: 250711, GateKey: 'pandora_blue', Id: 803, Title: 'Schwarzschild', Artist: 'Tsukasa', Bpm: 188,
            Charts: [
                demoChart('7', 7, [235, 16, 5, 4]),
                demoChart('9+', 9.7, [392, 33, 16, 2]),
                demoChart('12+', 12.9, [392, 65, 81, 11], 'Jack'),
                demoChart('14', 14.3, [819, 28, 49, 2], '“H”ack'),
                demoChart('14+', 14.9, [806, 22, 45, 2], '“H”ack underground'),
            ],
        },
        {
            FrameId: 250709, GateKey: 'pandora_green', Id: 799, Title: 'QZKago Requiem', Artist: 't+pazolite', Bpm: 257,
            Charts: [
                demoChart('7', 7, [270, 12, 11, 13]),
                demoChart('10+', 10.7, [509, 24, 24, 36]),
                demoChart('13', 13, [580, 55, 64, 32], '小鳥遊さん'),
                demoChart('14+', 14.8, [838, 12, 191, 64], 'チャン@DP皆伝'),
                demoChart('14+', 14.9, [861, 19, 211, 90], 'Garakuta Scramble!'),
            ],
        },
    ]
    const {FrameId, GateKey, ...info} = frames.find(f => String(f.FrameId) === route.query.frame) ?? frames[0]
    return {
        ...info, Type: 'SD', Genre: '舞萌', From: 'maimai FiNALE', IsNew: false,
        Prestige: {
            Tier: 'pandora_boxxx', AreaName: prestigeLabels.pandora_boxxx, FrameId, IconId: null, GateKey,
        },
    }
}

function buildDemoSong(): Song {
    if (route.query.demo === 'pandora') return demoPandora()
    if (route.query.demo === 'tsunagite') {
        return {
            Id: 11663, Title: '系ぎて', Type: 'DX', Artist: 'rintaro soma',
            Genre: '舞萌', Bpm: 88, From: 'maimai でらっくす BUDDiES', IsNew: false,
            Prestige: {Tier: 'tsunagite', AreaName: prestigeLabels.tsunagite, GateKey: 'kop5', FrameId: 11663, IconId: null},
            Charts: [
                demoChart('7', 7, [282, 26, 8, 14, 14]),
                demoChart('10', 10.5, [474, 28, 4, 25, 8]),
                demoChart('13+', 13.8, [525, 43, 82, 53, 39], 'Luxizhel'),
                demoChart('14+', 14.7, [862, 59, 73, 118, 88], 'maimai TEAM DX'),
                demoChart('15', 15, [1100, 40, 70, 90, 100], 'BEYOND THE MEMORiES'),
            ],
        }
    }
    if (route.query.demo === 'challenge') {
        return {
            Id: 11311, Title: '躯樹の墓守', Type: 'DX', Artist: '隣の庭は青い(庭師+Aoi)',
            Genre: '舞萌', Bpm: 211, From: 'maimai でらっくす UNiVERSE', IsNew: false,
            Prestige: {Tier: 'perfect_challenge', AreaName: '7sRef区域', GateKey: null, FrameId: null, IconId: null},
            Charts: [
                demoChart('6', 6, [214, 16, 6, 10, 6]),
                demoChart('9+', 9.8, [404, 24, 26, 10, 7]),
                demoChart('13', 13, [523, 71, 58, 59, 10], 'はっぴー'),
                demoChart('14+', 14.9, [761, 80, 116, 24, 57], '超七味星人'),
            ],
        }
    }
    if (route.query.demo === 'kaleidxscope') {
        // 仅预览时用「宙天」展示终曲棱镜，正式曲卡以服务端黑门标记为准。
        return {
            Id: 11753, Title: '宙天', Type: 'DX', Artist: 't+pazolite vs かねこちはる',
            Genre: '舞萌', Bpm: 125, From: 'maimai でらっくす PRiSM', IsNew: false,
            Prestige: demoPrestige('prism'),
            Charts: [
                demoChart('6', 6, [263, 16, 6, 13, 22]),
                demoChart('8+', 8.9, [416, 17, 11, 26, 8]),
                demoChart('13', 13.5, [397, 84, 43, 107, 29], 'Jack'),
                demoChart('14+', 14.9, [725, 55, 89, 82, 107], 'BELiZHEL vs Safari'),
            ],
        }
    }
    if (route.query.demo === 'kaleidxscope-gate') {
        return {
            Id: 11740, Title: '果ての空、僕らが見た光。', Type: 'DX', Artist: 'TAKU1175 ft.駄々子',
            Genre: '舞萌', Bpm: 178, From: 'maimai でらっくす PRiSM', IsNew: false,
            Prestige: demoPrestige('blue'),
            Charts: [
                demoChart('4', 4, [194, 17, 4, 8, 4]),
                demoChart('8', 8, [308, 16, 7, 26, 1]),
                demoChart('10+', 10.8, [335, 59, 34, 27, 44], 'サファ太'),
                demoChart('13+', 13.7, [590, 49, 103, 50, 28], 'Jack'),
            ],
        }
    }
    return {
        Id: 11102,
        Title: '封焔の135秒',
        Type: 'DX',
        Artist: '大国奏音',
        Genre: '舞萌',
        Bpm: 200,
        From: 'maimai でらっくす CiRCLE',
        IsNew: true,
        Charts: [
            {Level: '6',   Constant: 6.0,  Charter: '-',                 Notes: [215, 28, 16, 12, 8],   MaxDx: 837},
            {Level: '9',   Constant: 9.2,  Charter: '-',                 Notes: [342, 44, 38, 22, 14],  MaxDx: 1380},
            {Level: '12+', Constant: 12.8, Charter: '小鳥遊さん',         Notes: [524, 62, 74, 48, 28],  MaxDx: 2208},
            {Level: '14+', Constant: 14.8, Charter: '7.3GHz vs Phoenix', Notes: [748, 86, 124, 72, 54], MaxDx: 3252},
            {Level: '14+', Constant: 14.9, Charter: 'PANDORA BOXXX',     Notes: [812, 92, 138, 88, 66], MaxDx: 3588},
        ],
    }
}

if (route.query.demo !== undefined) {
    song.value = buildDemoSong()
} else {
    axios.get(context_get, {params: {id: route.query.id, name: 'SongData'}}).then(res => {
        song.value = res.data
    })
}

const isUtage = computed(() => isUtageId(song.value?.Id ?? 0))
const topIdx  = computed(() => (song.value?.Charts.length ?? 1) - 1)
const prestigeTier = computed(() => {
    const tier = song.value?.Prestige?.Tier
    return !isUtage.value && tier && Object.prototype.hasOwnProperty.call(prestigeLabels, tier) ? tier : null
})
const prestigeLabel = computed(() => prestigeTier.value ? prestigeLabels[prestigeTier.value] : '')
const gateKey = computed<GateKey | null>(() => {
    switch (prestigeTier.value) {
        case 'kaleidxscope': return song.value?.Prestige?.GateKey ?? 'prism'
        case 'pandora_boxxx': {
            const g = song.value?.Prestige?.GateKey
            return g && Object.prototype.hasOwnProperty.call(pandoraGateLabels, g) ? g : 'pandora'
        }
        case 'tsunagite': return 'kop5'
        default: return null
    }
})
const gateLabel = computed(() => {
    const key = gateKey.value
    if (!key) return ''
    if (key in pandoraGateLabels) return pandoraGateLabels[key as PandoraGate]
    switch (key) {
        case 'pandora': return 'FiNALE'
        case 'kop5': return 'KoP 5th FINAL'
        case 'prism': return 'FINALE PRISM'
        default: return key.toUpperCase() + ' GATE'
    }
})
const dedication = computed(() => {
    if (prestigeTier.value === 'tsunagite') return 'and you'
    if (gateKey.value === 'pandora_last') return 'THE LAST'
    return ''
})
const frameId = computed(() => song.value?.Prestige?.FrameId ?? prismReward.frame)
const heroSrc = computed(() => {
    if (prestigeTier.value === 'tsunagite') return '/assets/maimai/prestige/UI_Frame_11663_pv.png'
    if (frameId.value === 825) return '/assets/maimai/prestige/UI_Frame_825_pv.png'
    return `/assets/maimai/prestige/UI_Frame_${frameId.value}.png`
})
const iconId = computed(() => song.value?.Prestige?.IconId ?? prismReward.icon)

const theme = computed(() => {
    const main = themeMainOf(topIdx.value, isUtage.value)
    const onMain = !isUtage.value && topIdx.value === 4 ? '#4a1d78' : '#ffffff'
    return {main, onMain}
})

function DiffOf(i: number) {
    return isUtage.value ? UTAGE : DIFF[Math.min(i, DIFF.length - 1)]
}

const genreDisplay = computed(() => genreDisplayOf(song.value?.Genre))

const versionLogo = computed(() => versionLogoSrc(song.value?.From))

// 版本 logo 视觉左对齐：素材左侧透明留白按显示倍率（68px 高 / 素材 160px）补偿，
// 使可见字形左缘 = 标题左缘 92px
const logoStyle = computed(() => {
    const code = VERSION_CODE[song.value?.From ?? '']
    const trim = code ? (LOGO_BBOX_LEFT[code] ?? 0) * (68 / 160) : 5 * (68 / 292)
    return {marginLeft: `${(44 - trim).toFixed(1)}px`}
})

// 顶栏自适应：溢出时缩 genre 字号（真实测宽）
const headerEl = ref<HTMLElement | null>(null)
const genreFs  = ref(17)

async function FitHeader() {
    const h = headerEl.value
    if (!h) return
    genreFs.value = 17
    await nextTick()
    try { await document.fonts.ready } catch { /* 测量兜底 */ }
    for (let i = 0; i < 4 && h.scrollWidth > h.clientWidth && genreFs.value > 14; i++) {
        genreFs.value--
        await nextTick()
    }
}

const typeBadge = computed(() => typeBadgeSrc(song.value?.Type))

const coverSrc = ref('')
watchEffect(() => {
    if (song.value) coverSrc.value = coverSrcOf(song.value.Id)
})

function OnCoverError() {
    coverSrc.value = COVER_FALLBACK
}

// 标题真实测宽 auto-shrink
const TITLE_MAX = 110
const TITLE_MIN = 24
const titleEl   = ref<HTMLElement | null>(null)
const titleSize = ref(TITLE_MAX)

async function FitTitle() {
    const el = titleEl.value
    if (!el || !song.value) return
    titleSize.value = TITLE_MAX
    await nextTick()
    try {
        await Promise.all([
            document.fonts.load(`700 ${TITLE_MAX}px 'SEGA NewRodin'`, song.value.Title),
            document.fonts.ready,
        ])
    } catch { /* 测量兜底 */ }
    await nextTick()
    for (let pass = 0; pass < 4 && el.scrollWidth > el.clientWidth; pass++) {
        const next = Math.floor(titleSize.value * el.clientWidth / el.scrollWidth)
        titleSize.value = Math.max(TITLE_MIN, Math.min(next, titleSize.value - 1))
        await nextTick()
        if (titleSize.value <= TITLE_MIN) break
    }
}

// 物量数值居中自校正：渲染后量 Range 实框 vs 格子实框，把中心差值平移回去。
// transform 的 px 在 zoom 前坐标系、量测在 zoom 后视觉坐标系 → 用闭环迭代：
// 应用→复测残差→按实测响应比例补偿，对任意 zoom 自适应收敛
async function OpticalCenterValues() {
    await nextTick()
    try { await document.fonts.ready } catch { /* 量测兜底 */ }
    await nextTick()
    const delta = (cell: HTMLElement, val: HTMLElement) => {
        const range = document.createRange()
        range.selectNodeContents(val)
        const tb = range.getBoundingClientRect()
        const cb = cell.getBoundingClientRect()
        return (cb.left + cb.width / 2) - (tb.left + tb.width / 2)
    }
    document.querySelectorAll<HTMLElement>('.note-cell').forEach(cell => {
        const val = cell.querySelector<HTMLElement>('.note-value')
        if (!val || !(val.textContent ?? '').trim()) return
        val.style.transform = ''
        let shift = 0
        let scale = 1   // transform 本地 px → 视觉 px 的响应比例（zoom 影响），实测估计
        for (let pass = 0; pass < 3; pass++) {
            const d = delta(cell, val)
            if (Math.abs(d) <= 0.5) break
            const prev = shift
            shift += d / scale
            val.style.transform = `translateX(${shift.toFixed(2)}px)`
            const d2 = delta(cell, val)
            const applied = shift - prev
            if (Math.abs(applied) > 0.01) {
                const responded = d - d2
                if (responded > 0.01) scale = responded / applied
            }
        }
    })
}

// 双列等比缩放：左列 zoom=k、右列 zoom=m，解方程组
//   高度对齐: Hl·k = Hr·m
//   宽度填满: Wl·k + gap + Wr·m = avail
// 右列内部始终按 624 设计宽度排版（不会被挤），只整体温和缩放
const leftZoom  = ref(1)
const rightZoom = ref(1)

async function FitColumns() {
    leftZoom.value = 1
    rightZoom.value = 1
    await nextTick()
    try { await document.fonts.ready } catch { /* 量测兜底 */ }
    await nextTick()
    const left   = document.querySelector<HTMLElement>('.left-col')
    const charts = document.querySelector<HTMLElement>('.right-col')
    const last   = left?.lastElementChild
    const rLast  = charts?.lastElementChild
    if (!left || !charts || !last || !rLast) return
    // 两列盒都会被 flex stretch 拉高，自然高度一律按内容末端量
    const Hl = last.getBoundingClientRect().bottom - left.getBoundingClientRect().top
    const Hr = rLast.getBoundingClientRect().bottom - charts.getBoundingClientRect().top
    const Wl = 452, Wr = 624, GAP = 28
    const avail = (left.parentElement?.clientWidth ?? 1104) - GAP
    let m = avail / (Wl * Hr / Hl + Wr)
    m = Math.min(Math.max(m, 0.8), 1.15)
    let k = (Hr / Hl) * m
    const over = Wl * k + Wr * m - avail
    if (over > 0) {
        const s = avail / (Wl * k + Wr * m)
        k *= s
        m *= s
    }
    leftZoom.value  = Math.round(k * 1000) / 1000
    rightZoom.value = Math.round(m * 1000) / 1000
}

// 串行执行：缩放定稿之后再做数值光学居中（避免量测时序竞争）
watch(() => song.value?.Title, async () => {
    if (!song.value) return
    // 同步 demo 的首次 watch 发生在挂载前。等标题和两张顶栏图都就绪再量宽。
    if (prestigeTier.value) {
        await nextTick()
        const badges = headerEl.value?.querySelectorAll('img') ?? []
        await Promise.allSettled(Array.from(badges, img => img.decode()))
    }
    await FitTitle()
    await FitHeader()
    await FitColumns()
    await OpticalCenterValues()
}, {flush: 'post', immediate: true})

// DX 分星线（ordinal.ts dxScoreStar 同口径）。
// 有 Re:MASTER（5 谱）时出 MASTER + Re:MASTER 上下两栏，否则只出最高难度一栏
const STAR_PCT = [85, 90, 93, 95, 97]

function starOf(idx: number) {
    const c = song.value!.Charts[idx]
    return {
        idx,
        name:  DiffOf(idx).name,
        maxDx: c.MaxDx,
        cells: STAR_PCT.map(pct => {
            const threshold = Math.ceil(c.MaxDx * pct / 100)
            return {threshold, delta: threshold - c.MaxDx}
        }),
    }
}

const starInfos = computed(() => {
    const charts = song.value?.Charts
    if (!charts || charts.length === 0 || isUtage.value) return []
    return charts.length === 5 ? [starOf(3), starOf(4)] : [starOf(charts.length - 1)]
})

// ── 难度主题暗色背景（公用 bgKeyOf / cardBackground）──
const topKey = computed(() => bgKeyOf(topIdx.value, isUtage.value))

const rootStyle = computed(() => prestigeTier.value ? undefined : cardBackground(topKey.value))

const glowStyle = computed(() => prestigeTier.value ? undefined : ({
    background: `radial-gradient(620px 620px at 24% 30%, ${theme.value.main}30 0%, transparent 70%),
                 radial-gradient(520px 420px at 88% 6%, ${theme.value.main}1c 0%, transparent 70%)`,
}))

// 星线栏底：与难度行同语言，色染→暗的渐变界限更靠左（30% vs 行的 34%）
function starBlockStyle(i: number) {
    const c = DIFF_COLORS[i] ?? '#999'
    return {
        background: `linear-gradient(90deg, ${c}26 0%, rgba(0,0,0,0.42) 30%, rgba(0,0,0,0.42) 100%)`,
        border: '1px solid rgba(255,255,255,0.09)',
        '--rail-color': c,
    }
}

// 行主题色：宴谱粉、普通难度按 index
function rowColor(i: number) {
    return themeMainOf(i, isUtage.value)
}

function rowStyle(i: number) {
    const c = rowColor(i)
    return {
        border: '1px solid rgba(255,255,255,0.09)',
        '--rail-color': c,
        background: `linear-gradient(90deg, ${c}26 0%, rgba(0,0,0,0.42) 34%, rgba(0,0,0,0.42) 100%)`,
    }
}

// 行头右段统一宽度：取本曲所有难度中最长的等级 label 计宽（定数已移到徽章），
// 左段定宽 132 + 右段统一 → 各行横条总宽一致
const chipLvWidth = computed(() => {
    const maxLen = Math.max(0, ...(song.value?.Charts.map(c => c.Level.length) ?? []))
    return `${Math.round(maxLen * 10.2) + 46}px`   // Torus 18px 数字 ≈10.2px/字 + 左右 padding（含「+」余量）
})

// 定数徽章：深色底 + 难度色描边 + 同色大数字 + 霓虹光晕。非宴谱显示定数（带一位小数比纯
// 等级宽）→ 统一缩到 34px 使各行字号一致；宴谱无定数仍显示等级，超长略缩
function lvBadgeStyle(i: number) {
    const c = isUtage.value ? '#f04fc6' : DIFF_COLORS[i] ?? '#999'
    const glow = {
        background: 'rgba(8, 8, 16, 0.35)',
        border: `2.5px solid ${c}`,
        color: c,
        boxShadow: `0 0 18px ${c}66, inset 0 0 12px ${c}2e`,
        textShadow: `0 0 10px ${c}88`,
    }
    if (!isUtage.value) return {...glow, fontSize: '34px'}
    const lv = song.value?.Charts[i]?.Level ?? ''
    return {...glow, ...(lv.length >= 4 ? {fontSize: '30px'} : {})}
}

function textUnits(s: string, latin: number) {
    let w = 0
    for (const c of s) w += (c.codePointAt(0) ?? 0) > 0xFF ? 1.0 : latin
    return w
}

// 谱师缺省（- / N/A / 空，常见于 BASIC/ADVANCED）统一显示占位 N/A
function hasCharter(charter: string) {
    return !!charter && charter !== '-' && charter !== 'N/A'
}

function charterText(charter: string) {
    return hasCharter(charter) ? charter : 'N/A'
}

// 谱师名义（纯日西文 → NewRodin EB）auto-shrink 完整显示
function charterStyle(charter: string, budget: number, max: number, min: number) {
    const u = Math.max(textUnits(charter, 0.8), 1)
    return {fontSize: `${Math.max(min, Math.min(max, Math.floor(budget / u)))}px`}
}

const noteColors: Record<string, string> = {
    TAP: '#ff7bac', HOLD: '#ffd23e', SLIDE: '#53c8ff', TOUCH: '#3fe0c5', BREAK: '#ff9f1c',
}

function noteLabels(chart: Chart) {
    return chart.Notes.length === 5
        ? ['TAP', 'HOLD', 'SLIDE', 'TOUCH', 'BREAK']
        : ['TAP', 'HOLD', 'SLIDE', 'BREAK']
}

function totalCombo(chart: Chart) {
    return chart.Notes.reduce((a, b) => a + b, 0)
}

// 颜色向白混色提亮（t∈0..1，1=纯白）——暗底上比降透明度更浅
function lighten(hex: string, t: number) {
    const n = parseInt(hex.slice(1), 16)
    const f = (v: number) => Math.round(v + (255 - v) * t)
    return `rgb(${f((n >> 16) & 255)}, ${f((n >> 8) & 255)}, ${f(n & 255)})`
}

// 达成率损失（同 mai 容错率 / MaiMaiSong.NoteScore 口径）：
// x = 100/(tap+2*hold+3*slide+5*break+touch)，y = 1/break（绝赞 bonus 共 1%）
function noteXY(chart: Chart) {
    const n = chart.Notes
    const tap = n[0], hold = n[1], slide = n[2]
    const touch = n.length === 5 ? n[3] : 0
    const brk = n[n.length - 1]
    const x = 100 / (tap + 2 * hold + 3 * slide + 5 * brk + touch)
    const y = brk > 0 ? 1.0 / brk : 0
    return {x, y}
}

// TAP/HOLD/SLIDE/TOUCH 的 MISS 损失：x / 2x / 3x / x
function noteLoss(chart: Chart, label: string): string {
    const {x} = noteXY(chart)
    const v = label === 'HOLD' ? 2 * x : label === 'SLIDE' ? 3 * x : x
    return v.toFixed(4)
}

// BREAK 显示 50 落损失（绝赞 2600→2550，每个减 0.25y，同容错率文案口径）
function break50Loss(chart: Chart): string {
    return (0.25 * noteXY(chart).y).toFixed(4)
}

</script>

<style scoped lang="postcss" src="@/assets/css/maimai/song_card.pcss"/>

<style scoped lang="postcss">
/* 机台斜纹 */
.stripe-layer {
    background: repeating-linear-gradient(
        -38deg,
        rgba(255, 255, 255, 0.028) 0 3px,
        transparent 3px 26px
    );
}

/* ── 顶栏 ── */
.id-pill {
    font-family: 'Torus', sans-serif;
    font-weight: bold;
    font-size: 22px;
    letter-spacing: 0.08em;
    color: #fff;
    background: var(--pill-bg);
    padding: 5px 18px;
    border-radius: 9999px;
    box-shadow: var(--pill-shadow);
}

.bpm-pill {
    display: inline-flex;
    align-items: center;
    gap: 9px;
    color: #fff;
    background: var(--pill-bg);
    padding: 5px 18px 5px 14px;
    border-radius: 9999px;
    box-shadow: var(--pill-shadow);
}

.bpm-num {
    font-family: 'Torus', sans-serif;
    font-weight: bold;
    font-size: 22px;
    line-height: 1.2;
}

.is-utage .id-pill {
    background: rgba(122, 22, 110, 0.85);
}

.cover-frame {
    padding: 6px;
    border-radius: 30px;
    background: rgba(255, 255, 255, 0.75);
    /* 下坠柔影收紧：避免视觉下界超出右列（盒子本身已对齐） */
    box-shadow: 0 0 0 1px rgba(255, 255, 255, 0.8),
                0 8px 20px -12px rgba(0, 0, 0, 0.5);
}

.new-chip {
    font-family: 'Torus', sans-serif;
    font-weight: bold;
    font-size: 15px;
    letter-spacing: 0.22em;
    color: #fff;
    padding: 5px 14px 4px 16px;
    border-radius: 9999px;
    background: var(--new-chip-bg);
    box-shadow: var(--new-chip-shadow);
    text-shadow: 0 1px 2px rgba(0, 0, 0, 0.2);
}

.meta-chip {
    font-family: 'SEGA NewRodin', 'Microsoft YaHei', 'PingFang SC', sans-serif;
    font-weight: bold;
    font-size: 17px;
    letter-spacing: 0.05em;
    color: var(--chip-ink);
    padding: 5px 16px;
    border-radius: 9999px;
    background: var(--chip-bg);
    box-shadow: var(--chip-ring),
                0 3px 10px rgba(90, 40, 120, 0.15);
    backdrop-filter: blur(8px);
}

/* ── 标题 / 曲师 ── */
.mai-song-title {
    font-family: 'SEGA NewRodin', 'Microsoft YaHei', 'PingFang SC', sans-serif;
    font-weight: 700;
    /* 整数行高：小数行高会把下方布局推到小数像素，条底边抗锯齿在分割线缺口处发亮 */
    line-height: 1;
    color: #fff;
    text-shadow: 0 2px 4px rgba(0, 0, 0, 0.5), 0 4px 22px rgba(0, 0, 0, 0.4);
    white-space: nowrap;
    overflow: hidden;
    /* overflow 在 padding 边裁切，故底部 padding 是给降部（g/y/p 等）留的安全区，margin 抵消其布局影响。
       字号 auto-shrink 到 110px，固定 10px 不够会切掉降部，底部改用 em 随字号缩放。 */
    padding-block: 8px 0.22em;
    margin-block: -8px -0.22em;
}

.artist-line {
    font-family: 'Torus', 'SEGA Maru Gothic', 'Microsoft YaHei', 'PingFang SC', sans-serif;
    font-size: 23px;
    font-weight: bold;
    line-height: 33px;
    color: rgba(255, 255, 255, 0.88);
    display: -webkit-box;
    -webkit-line-clamp: 2;
    -webkit-box-orient: vertical;
    overflow: hidden;
}

/* ── 谱面信息 ── */
.section-tag {
    font-family: 'Microsoft YaHei', sans-serif;
    font-weight: bold;
    font-size: 23px;
    letter-spacing: 0.12em;
    border-radius: 9999px;
    padding: 4px 22px;
    box-shadow: 0 0 0 2px rgba(255, 255, 255, 0.8), 0 4px 12px rgba(90, 40, 120, 0.25);
}

/* 行头双层 chip：左段难度色放难度名，右段淡化同色放等级（定数已移到徽章）。
   宽度统一固定、内部分栏定宽 → 各行横条整齐对位 */
.diff-chip-long {
    display: inline-flex;
    align-items: stretch;
    overflow: hidden;
    border-radius: 10px 0 14px 0;   /* 右端也只下角圆（上角方），与分割线一致 */
    box-shadow: 0 2px 8px rgba(0, 0, 0, 0.35);
}

/* 左段右缘做半药丸凸弧伸进右段（弧度=条右端圆角） */
.chip-name-seg {
    display: flex;
    align-items: center;
    justify-content: center;
    width: 132px;
    padding: 9px 10px 10px 8px;
    font-family: 'SEGA NewRodin', 'Microsoft YaHei', 'PingFang SC', sans-serif;
    font-weight: 900;
    font-size: 15px;
    letter-spacing: 0.04em;
    line-height: 1;
    text-shadow: 0 1px 2px rgba(0, 0, 0, 0.18);
    border-radius: 0 0 14px 0;   /* 分割线只下角圆（上角方），弧度与条右端(14px)一致 */
    position: relative;
    z-index: 1;
}

/* 高度凑偶数 38px：奇数高在 1.5x 设备倍率下底边落半像素，浅段半像素混色像一条深线 */
.chip-lv-seg {
    display: flex;
    align-items: center;
    justify-content: center;
    flex: none;
    margin-left: -14px;
    padding: 10px 16px 10px 26px;
    font-family: 'Torus', sans-serif;
    font-weight: bold;
    font-size: 18px;
    line-height: 1;
    text-shadow: 0 1px 2px rgba(0, 0, 0, 0.3);
}

/* 等级徽章：行右侧下方居中放大号标级 */
.lv-badge {
    position: absolute;
    right: 14px;
    bottom: 10px;
    width: 86px;
    height: 86px;
    border-radius: 22px;
    display: flex;
    align-items: center;
    justify-content: center;
    font-family: 'Torus', sans-serif;
    font-weight: bold;
    font-size: 41px;
    line-height: 1;
}

.label-cjk {
    font-family: 'Microsoft YaHei', sans-serif;
    font-weight: bold;
}

.note-cell {
    flex: 1 1 0;
    text-align: center;
    min-width: 0;
}

.note-cell--break {
    flex: 1.32 1 0;
}

/* 独立分隔线：COMBO 居中于两线之间，MAX DX 与左线间距对称 */
.sep-line {
    width: 2px;
    align-self: stretch;
    background: rgba(255, 255, 255, 0.22);
    margin: 0 6px;
}

/* 单 note MISS 达成率损失（防糊底线 >= 14px，高对比度） */
.note-loss {
    font-family: 'Torus', sans-serif;
    font-weight: bold;
    font-size: 14px;
    line-height: 1.15;
    letter-spacing: -0.02em;
    margin-top: 3px;
    color: rgba(255, 255, 255, 0.80);
    white-space: nowrap;
}

.note-label {
    font-family: 'Torus', sans-serif;
    font-weight: bold;
    font-size: 15px;
    letter-spacing: 0.02em;
    white-space: nowrap;
    text-shadow: 0 1px 3px rgba(0, 0, 0, 0.65);
}

/* 居中数字不用 tabular-nums："1" 的等宽位空白会造成墨迹偏右的视觉错位 */
.note-value {
    font-family: 'Torus', sans-serif;
    font-weight: bold;
    font-size: 30px;
    line-height: 1.1;
    color: #fff;
    text-shadow: 0 2px 4px rgba(0, 0, 0, 0.55);
}

/* ── 页脚 ── */
.footer-text {
    font-family: 'Torus', sans-serif;
    font-weight: bold;
    font-size: 14px;
    letter-spacing: 0.32em;
    color: rgba(255, 255, 255, 0.74);
}

/* ── 左列 DX 分星线（两栏 w-full 自动等宽，总宽贴住封面 452px） ── */
.chart-row {
    --rail-width: 4px;
    --rail-top: 48px; /* 避开顶部 38px 高的难度标题色块。 */
    --rail-bottom: 10px;
}

.star-block {
    --rail-width: 4px;
    --rail-top: 10px;
    --rail-bottom: 10px;
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 4px;
    width: 100%;
    padding: 10px 10px 10px 16px;
    border-radius: 10px;
}

.star-head-title {
    font-family: 'Torus', sans-serif;
    font-weight: bold;
    font-size: 14px;
    letter-spacing: 0.06em;
    color: rgba(255, 255, 255, 0.80);
}

.star-head-sub {
    font-family: 'Torus', 'Microsoft YaHei', sans-serif;
    font-weight: bold;
    font-size: 14px;
    color: #fff;
    margin-top: 2px;
    white-space: nowrap;
}

.star-head-max {
    font-family: 'Torus', sans-serif;
    font-weight: bold;
    font-size: 14px;
    color: rgba(255, 255, 255, 0.82);
    margin-top: 2px;
}

.star-cell {
    width: 56px;
    text-align: center;
}

.star-icon {
    display: block;
    width: 34px;
    height: 34px;
    margin: 0 auto;
    object-fit: contain;
}

.star-thresh {
    font-family: 'Torus', sans-serif;
    font-weight: bold;
    font-size: 16px;
    line-height: 1.2;
    color: #fff;
    text-shadow: 0 2px 4px rgba(0, 0, 0, 0.45);
    margin-top: 2px;
}

.star-delta {
    font-family: 'Torus', sans-serif;
    font-weight: bold;
    font-size: 14px;
    line-height: 1.15;
    color: rgba(255, 255, 255, 0.78);
}

/* ── 特殊曲：颜色只作用于外框、眉栏和分隔线，谱面仍使用原难度色。 ── */
[data-prestige="perfect_challenge"] {
    --foil: linear-gradient(105deg, #e83951, #ffad46 24%, #fff2ac 42%, #f76337 69%, #a10c2c 87%, #ffcf64);
    --ink: #ffdf9d;
    --edge: #ffb94d;
    --pill-bg: #320b17;
    --pill-shadow: inset 0 0 0 1px #ffc47845, 0 3px 10px #0e000966;
    --chip-ink: #451223;
    --chip-bg: #ffe3b8;
    --chip-ring: 0 0 0 1px #fff0bb;
    background:
        radial-gradient(ellipse 500px 380px at 93% 5%, #ffaf3821, #ef17352b 47%, transparent 95%),
        radial-gradient(ellipse 470px 510px at 21% 53%, #ffae442b, #dc0d3563 50%, transparent 96%),
        linear-gradient(158deg, #260710, #14040a 56%, #070206);
}

[data-prestige="perfect_challenge"] .stripe-layer {
    background: repeating-linear-gradient(-54deg, rgba(255, 196, 86, .045) 0 1px, transparent 1px 7px,
                rgba(225, 40, 72, .055) 7px 10px, transparent 10px 18px);
    mask-image: linear-gradient(155deg, black 20%, #0009 53%, transparent 88%);
}

/* 错开的金属切面，收束在右上角 */
[data-prestige="perfect_challenge"] .stripe-layer::after {
    content: '';
    position: absolute;
    inset: 0 0 auto auto;
    width: 520px;
    height: 370px;
    background: linear-gradient(-54deg, transparent 32%, #ff6b5938 32.2%, #ff35420d 32.5% 39%,
        transparent 39% 40%, #ffc4564a 40.2%, #ffad4012 40.4% 43%, transparent 43% 45%,
        #ff66623d 45.2%, #d11e3426 45.5% 62%, transparent 62%);
    mask-image: linear-gradient(210deg, black, transparent 75%);
}

[data-prestige="kaleidxscope"] {
    --gate: #85f6ff;
    --foil: linear-gradient(110deg, #4ff4ff, #b6ebff 14%, #9078ff 30%, #f6a9ff 47%, #ff5fd2 58%, #ffe79e 76%, #8affef 92%, #4ff4ff);
    --ink: #cef9ff;
    --edge: var(--gate);
    --pill-bg: #0c0b27e6;
    --pill-shadow: inset 0 0 0 1px color-mix(in srgb, var(--gate) 44%, transparent), 0 3px 10px #08022180;
    --chip-ink: #1c1740;
    --chip-bg: #e2efff;
    background:
        radial-gradient(ellipse 470px 375px at 89% 12%, color-mix(in srgb, var(--gate) 33%, transparent), transparent 87%),
        radial-gradient(ellipse 410px 340px at 63% 0, #a96bff38, transparent),
        radial-gradient(ellipse 500px 440px at 28% 55%, #a96bff50, transparent),
        radial-gradient(ellipse 325px 475px at 3% 54%, #4ff4ff38, transparent),
        radial-gradient(ellipse 430px 295px at 20% 76%, #ff5fd226, transparent),
        linear-gradient(162deg, #07091a, #0b0720 54%, #04030c);
}

[data-gate="blue"]   { --gate: #58a6ff; }
[data-gate="white"]  { --gate: #f0fbff; }
[data-gate="purple"] { --gate: #bf83ff; }
[data-gate="black"]  { --gate: #8891ae; }
[data-gate="yellow"] { --gate: #ffda58; }
[data-gate="red"]    { --gate: #ff536b; }

[data-prestige="kaleidxscope"] .stripe-layer {
    background:
        radial-gradient(1.5px 1.5px at 31px 40px, #ffffffa3, transparent) 0 0 / 159px 153px,
        radial-gradient(1px 1px at 26px 30px, #cff8ffb0, transparent) 0 0 / 87px 125px;
    mask-image: linear-gradient(170deg, transparent 18%, black 56%, #0005);
}

[data-gate="prism"] .stripe-layer {
    box-shadow: inset -82px 0 140px -100px #ffe79ed9, inset 15px 70px 130px -95px #ff5fd2;
}

.crystal-light {
    --light: color-mix(in srgb, var(--gate) 72%, #c3faff);
    position: absolute;
    left: 0;
    top: 310px;
    width: 144px;
    height: calc(100% - 380px);
    pointer-events: none;
    background: radial-gradient(ellipse 255px 400px at 2% 48%, #03051cba, #06072380 46%, transparent 78%);
    mask-image: linear-gradient(transparent, black 155px, black calc(100% - 118px), transparent),
                linear-gradient(90deg, black 40px, #000e 52px, #0008 68px, #0002 83px, transparent 92px);
    mask-composite: intersect;
}

/* AFTER PANDORA 的暖色反光接续奖励框里的晨光。 */
.crystal-light[data-frame="550303"] {
    --light: color-mix(in srgb, #ffe9ad 82%, var(--gate));
}

.dispersion {
    opacity: .4;
    mix-blend-mode: screen;
}

/* FiNALE：底色从石榴红沉入炭黑，金色集中在金属边缘。 */
[data-prestige="pandora_boxxx"] {
    --foil: linear-gradient(112deg, #824426, #efc57d 13%, #fff1c9 19%, #b27840 32%, #762835 47%,
        #b86543 56%, #ffdfa1 73%, #ffefd2 79%, #9a562b 94%, #d99b5d);
    --ink: #efce95;
    --edge: #dfaa61;
    --gate: var(--edge);
    --pill-bg: #1b0e15;
    --pill-shadow: inset 0 0 0 1px #e6bd786b, inset 0 2px 4px #faaa6621, 0 3px 12px #08010499;
    --chip-bg: #f6dfb8;
    --chip-ink: #35101a;
    --chip-ring: 0 0 0 1px #fff0d7;
    --glint-left: #ffce75;
    --glint-pearl: #fff0c7;
    --glint-right: #ff984b;
    --glint-end: #ac1538;
    --resonance: #98183152;
    --afterglow: #b5542b20;
    background:
        radial-gradient(ellipse 520px 330px at 80% 21%, var(--afterglow), transparent),
        radial-gradient(ellipse 490px 560px at 18% 53%, var(--resonance), transparent),
        radial-gradient(ellipse 550px 420px at 96% 68%, #770d282b, transparent),
        radial-gradient(ellipse 320px 275px at 10% 83%, #c7863b18, transparent),
        linear-gradient(158deg, #120d12, #1a0b12 38%, #0c090e 69%, #070609);
}

[data-gate="pandora_green"]    { --gate: #6fe678; }
[data-gate="pandora_blue"]     { --gate: #66b8ff; }
[data-gate="pandora_pink"]     { --gate: #ff7ec6; }
[data-gate="pandora_murasaki"] { --gate: #c58cff; }
[data-gate="pandora_milk"]     { --gate: #f5f2ff; }
[data-gate="pandora_orange"]   { --gate: #ffa64d; }

[data-gate="pandora_last"] {
    --foil: linear-gradient(110deg, #b36a34, #ffcd72 12%, #fff6d5 21%, #cc8743 36%, #a33645 49%,
        #a489c5 54%, #e59867 62%, #fff2bd 75%, #d0954a 91%, #ffe8b8);
    --ink: #ffdc96;
    --edge: #ffc265;
    --resonance: #b21b375c;
    --afterglow: #8557d149;
}

/* 系ぎて：蓝黑天幕下的冷暖两束折射光，呼应 PV 中的丝带。 */
[data-prestige="tsunagite"] {
    --foil: linear-gradient(106deg, #54dfff, #c8f7ff 13%, #f9ffff 22%, #70bcff 38%,
        #c2acff 53%, #ff93dc 68%, #ffe2fa 76%, #79eaff 96%);
    --ink: #c2f5ff;
    --edge: #76e5ff;
    --gate: var(--edge);
    --pill-bg: #041b31;
    --pill-shadow: inset 0 0 0 1px #8de8ff80, inset 0 2px 4px #54bcff33, 0 3px 12px #000d21a6;
    --chip-bg: #d3f6ff;
    --chip-ink: #06233f;
    --chip-ring: 0 0 0 1px #f4ffff;
    --glint-left: #67eaff;
    --glint-pearl: #e9ffff;
    --glint-right: #ff8bda;
    --glint-end: #996bff;
    background:
        radial-gradient(ellipse 555px 360px at 70% 18%, #2d9ce644, transparent),
        radial-gradient(ellipse 480px 545px at 14% 50%, #079ace50, transparent),
        radial-gradient(ellipse 430px 380px at 30% 74%, #c446ad33, transparent),
        radial-gradient(ellipse 470px 430px at 91% 64%, #24589333, transparent),
        linear-gradient(163deg, #04152b, #031a30 38%, #030f20 72%, #020817);
}

/* 只在曲绘左侧留白中接光，提前淡出，避免切面压到封面和页脚。 */
[data-prestige="pandora_boxxx"] .stripe-layer,
[data-prestige="tsunagite"] .stripe-layer {
    top: 332px;
    bottom: 62px;
    width: 92px;
    mask-image: linear-gradient(transparent, black 22%, black 77%, transparent),
                linear-gradient(90deg, black 28%, #000a 65%, transparent);
    mask-composite: intersect;
}

[data-prestige="pandora_boxxx"] .stripe-layer {
    background:
        linear-gradient(114deg, transparent 31%, #efba7021 31.2%, #e9a65b09 32%, #11080b00 40%),
        linear-gradient(65deg, transparent 44%, #ffd69724 44.2%, #d3935114 44.5%, #180a0e00 50%),
        linear-gradient(143deg, transparent 63%, #cc854b21 63.2%, #47161936 67%, transparent 72%),
        linear-gradient(108deg, #060407b3, #12091033 39%, #06050a80 39.3%, transparent 61%);
}

[data-prestige="tsunagite"] .stripe-layer {
    background:
        radial-gradient(ellipse 266px 460px at 293px 37%, transparent 95%, #7ff4ff12 99.6%, #c0f9ff38 100%, transparent 100.4%),
        radial-gradient(ellipse 254px 465px at -208px 70%, transparent 91%, #f290ff18 97%, #eeabfd29 97.5%, transparent 98%),
        linear-gradient(151deg, transparent 54%, #89deff24 54.2%, #53c6ff0a 55%, transparent 60%),
        linear-gradient(112deg, #02102399, #53c6ff0c 42%, #01122780 42.3%, transparent 60%);
}

/* 保留奖励框的原比例和上沿；插画、侧光和暗幕一起淡入下方星空。 */
.reward-hero {
    --title-shade: linear-gradient(90deg, #06081bf7, #090a22ed 28%, #0b0c29cc 50%, #0c0e3099 61%, transparent 74%);
    position: absolute;
    inset: 0 0 auto;
    /* 在位移和滤镜所在的图层裁切，防止全页截图把画布外的内容计入滚动宽度。 */
    overflow: clip;
    contain: paint;
    pointer-events: none;
    mask-image: linear-gradient(to bottom, #000 0%, #000000f0 56%, #00000073 78%, transparent 100%);
}

.reward-hero img {
    width: 100%;
    height: auto;
}

/* 宙天和 PRiSM 的暗色天幕保留更多暮光与星光。 */
.reward-hero[data-frame="500402"],
.reward-hero[data-frame="550305"] {
    --title-shade: linear-gradient(90deg, #06081be8, #090a22c2 28%, #0b0c2999 50%, transparent 72%);
}

/* 方块和拥抱的两人位于原图中线，向右移出标题区，并柔化移入画面的左边缘。 */
.reward-hero[data-frame="550303"] img {
    transform: translateX(20%);
    /* 避开方块左下方原画自带的曲名。 */
    mask-image: linear-gradient(56deg, transparent 48%, black 56%);
}

.reward-hero[data-frame="550307"] img {
    transform: translateX(29%);
    mask-image: linear-gradient(90deg, transparent, black 29%);
}

.reward-hero::after {
    content: '';
    position: absolute;
    inset: 0;
    background:
        linear-gradient(180deg, #06081e94, transparent 25%),
        linear-gradient(180deg, transparent 55%, #09091f24 62%, #08081edb 78%, #08081e),
        var(--title-shade);
}

/* BLACKBOX：折射晕在玻璃后方，原图曲名止于 57%，外环始于 61%。 */
.reward-hero[data-frame="550302"] {
    background:
        radial-gradient(ellipse 172px 156px at 93% 30%, #62e4ff48, transparent 87%),
        radial-gradient(ellipse 214px 153px at 80% 42%, #9d85ff47, transparent 92%),
        radial-gradient(ellipse 248px 198px at 86% 28%, #242359, #44387580 55%, #466e973d 68%, transparent 84%),
        linear-gradient(112deg, #06081b 32%, #100f2c 72%, #08091f);
    mask-image: linear-gradient(black 55%, #000e 74%, transparent 98%);
}

.reward-hero[data-frame="550302"]::after {
    content: none;
}

.blackbox-glass {
    display: block;
    width: 77%;
    margin-left: auto;
    mask-image: linear-gradient(90deg, transparent 57.5%, black 61.5%),
                linear-gradient(black 78%, #000d 86%, transparent 91%);
    mask-composite: intersect;
}

/* 顶栏、标题和谱面分开压光。底部在 CHART DATA 上沿（约 376px）前收暗。 */
[data-prestige="pandora_boxxx"] .reward-hero {
    --ground: #110a11;
    --header-shade: linear-gradient(#0e0814b3, transparent 30%);
    --glaze: transparent;
    background: var(--ground);
}

[data-prestige="pandora_boxxx"] .reward-hero::after,
[data-prestige="tsunagite"] .reward-hero::after {
    background:
        linear-gradient(transparent 54%, color-mix(in srgb, var(--ground) 19%, transparent) 62%,
            color-mix(in srgb, var(--ground) 83%, transparent) 74%, var(--ground) 85%),
        var(--header-shade), var(--title-shade), var(--glaze);
}

/* QZKago：遮掉黄底与左上印章，将双眼移出长标题。 */
.reward-hero[data-frame="250709"] {
    --title-shade: linear-gradient(90deg, #100b11 22%, #170c15fc 39%, #150d16ed 50%, #140c15b8 61%, transparent 70%);
    --header-shade: linear-gradient(#110916df, #130c18a8 15%, transparent 37%);
}

.reward-hero[data-frame="250709"] img {
    transform-origin: right top;
    transform: translate(5%, -9%) scale(0.81);
    mask-image: linear-gradient(black 86%, transparent 100%);
}

/* Schwarzschild：低亮星尘透过暗幕，右侧刃光保持冷白。 */
.reward-hero[data-frame="250711"] {
    --title-shade: linear-gradient(90deg, #0c0a13ba, #120d19a6 36%, #110c18ba 59%, transparent 74%);
    --header-shade: linear-gradient(#0a0b164d, transparent 23%);
}

.reward-hero[data-frame="250711"] img {
    transform: translateY(-13%);
    mask-image: linear-gradient(black 84%, transparent 100%);
}

/* Alea jacta est!：纯白网格在标题末端仍有深色遮罩，剑柄上方提前放光。 */
.reward-hero[data-frame="250712"] {
    --title-shade: linear-gradient(90deg, #100a11fd, #180d17f8 37%, #130b15e8 56%, #120b14ca 64%, #25101a5c 73%, transparent 83%);
    --header-shade: radial-gradient(ellipse 990px 218px at 36% -4%, #120a13fc, #120b14d9 57%, transparent);
    --glaze: #370e161f;
}

.reward-hero[data-frame="250712"] img {
    transform-origin: right top;
    transform: translateY(-9%) scale(0.92);
    mask-image: linear-gradient(black 84%, transparent 100%);
}

/* FFT 的标题很短，让鲨鱼尾部也能从左侧暗幕中浮现。 */
.reward-hero[data-frame="250713"] {
    --title-shade: linear-gradient(90deg, #100b12fc, #120a14ed 14%, #100a14d1 32%, #170d1b70 47%, transparent 62%);
    --header-shade: radial-gradient(ellipse 740px 185px at 34% 2%, #0c0914de, #0e09159c 52%, transparent);
}

/* 雷切-RAIKIRI-：官方 PV 红白霓虹鸟居定格，避免与曲绘交叉激光同质化。 */
.reward-hero[data-frame="825"] {
    --title-shade: linear-gradient(90deg, #100910 12%, #170a13e6 34%, #150912c8 48%, #13091068 60%, transparent 72%);
    --header-shade: linear-gradient(#100812a8, transparent 26%);
}

.reward-hero[data-frame="825"] img {
    transform-origin: right top;
    transform: translate(12%, -3%) scale(0.84);
    mask-image: linear-gradient(90deg, transparent 8%, black 28%),
                linear-gradient(black 84%, transparent 100%);
    mask-composite: intersect;
}

/* the EmpErroR：抬高下半幅的八音盒，顶部白场独立收光。 */
.reward-hero[data-frame="250715"] {
    --title-shade: linear-gradient(90deg, #100a11 13%, #190c15fa 36%, #130912eb 51%, #120914bc 63%, #1c0a1247 71%, transparent 79%);
    --header-shade: linear-gradient(#100912f5, #120a14cf 14%, #1b0b178a 24%, transparent 44%);
    --glaze: #440c1814;
}

.reward-hero[data-frame="250715"] img {
    transform: translate(12%, -14%);
}

/* 终曲的光核避开标题末字，保留云层与轨道的纵深。 */
.reward-hero[data-frame="250717"] {
    --title-shade: linear-gradient(90deg, #100a11 6%, #110b16a6 34%, #110a17bf 55%, #120b199c 63%, transparent 72%);
    --header-shade: linear-gradient(#0f0916a8, transparent 31%);
}

.reward-hero[data-frame="250717"] img {
    transform: translateX(5%);
}

/* 水晶落在短标题与浮岛之间，顶部保留轻薄天光，眉栏背后延长一段暗部。 */
[data-prestige="tsunagite"] .reward-hero {
    --ground: #04172b;
    --title-shade: linear-gradient(90deg, #041426 10%, #041932f0 24%, #031a32da 34%, #04213b92 44%, transparent 57%);
    --header-shade: radial-gradient(ellipse 880px 230px at 29% -2%, #031429f7, #041c35cc 61%, transparent);
    --glaze: #09549b0a;
    background: var(--ground);
}

[data-prestige="tsunagite"] .reward-hero img {
    transform: translateX(9%);
    filter: saturate(1.23) contrast(1.06);
}

/* 把右侧留给人物，标题仍由 FitTitle 按实际字宽缩放。 */
[data-gate] header {
    max-width: 790px;
}

[data-prestige="pandora_boxxx"] header,
[data-prestige="tsunagite"] header {
    max-width: 744px;
}

[data-gate] .mai-song-title {
    width: 700px;
    line-height: 108px;
    overflow-clip-margin: 40px;
    overflow: clip;
    text-shadow: 0 3px 5px #030412, 0 6px 22px #030419d9, 0 0 34px #080b28a6;
}

[data-gate] .artist-line {
    width: 700px;
    color: #f0f2ff;
    text-shadow: 0 2px 3px #030416, 0 0 10px #030317, 0 0 20px #05051c;
}

[data-gate] .chart-header {
    text-shadow: 0 2px 4px #05061c, 0 0 12px #080824;
}

[data-gate] .chart-header .section-tag {
    text-shadow: none;
}

[data-prestige]::before {
    content: '';
    position: absolute;
    z-index: 1;
    inset: 0 0 auto;
    height: 3px;
    background: var(--foil);
    box-shadow: 0 0 14px color-mix(in srgb, var(--edge) 60%, transparent);
}

/* 独立眉栏不参与顶栏宽度和双列高度计算。 */
.prestige-bar {
    display: flex;
    align-items: center;
    gap: 14px;
    height: 44px;
    margin-top: 16px;
    color: var(--ink);
    font: 700 20px/1 'Torus', sans-serif;
    white-space: nowrap;
}

.prestige-emblem {
    display: inline-flex;
    flex: none;
    align-items: center;
    gap: 10px;
    height: 100%;
    padding: 0 22px 0 4px;
    letter-spacing: .16em;
    border-radius: 99px;
    border: 2px solid transparent;
    color: #ffe8a8;
    background: linear-gradient(110deg, #9f1626, #5d061b 40%, #370711 76%, #891522) padding-box, var(--foil) border-box;
    box-shadow: inset 0 1px 0 #ffffff40, inset 0 -2px 6px #19000866, 0 0 18px #fc294038;
    text-shadow: 0 1px 2px #3d0112, 0 0 9px #ffab4959;
}

[data-prestige="kaleidxscope"] .prestige-emblem {
    color: #f3fbff;
    background: linear-gradient(115deg, #182347, #090921 42%, #1d123a 86%, #302444) padding-box, var(--foil) border-box;
    box-shadow: inset 0 1px 0 #ffffff38, 0 0 18px #936bff45;
    text-shadow: 0 0 10px color-mix(in srgb, var(--gate) 60%, transparent);
}

.prestige-crest {
    width: 40px;
    height: 40px;
    object-fit: contain;
    filter: drop-shadow(0 1px 4px color-mix(in srgb, var(--edge) 52%, transparent));
}

[data-prestige="pandora_boxxx"] .prestige-emblem {
    color: #ffedc5;
    background: linear-gradient(112deg, #482026, #210c14 29%, #140b11 66%, #551623) padding-box,
                var(--foil) border-box;
    box-shadow: inset 0 1px 1px #ffedb74d, inset 0 -3px 6px #06030799, 0 3px 14px #07020699, 0 0 19px #c746302b;
    text-shadow: 0 1px 2px #18080c, 0 0 10px #ffb35747;
}

[data-prestige="pandora_boxxx"] .prestige-crest {
    width: 52px;
    height: 52px;
    margin-inline: -5px;
    filter: url(#mai-gilt) drop-shadow(0 1px 1px #100509) drop-shadow(0 0 3px #ffb54066);
}

[data-prestige="tsunagite"] .prestige-emblem {
    color: #f2feff;
    letter-spacing: .13em;
    background: linear-gradient(118deg, #0b4461, #06182d 33%, #08223d 73%, #462851) padding-box,
                var(--foil) border-box;
    box-shadow: inset 0 1px 1px #d3fbff50, 0 3px 14px #010e24a8, 0 0 18px #54deff36;
    text-shadow: 0 1px 3px #041321, 0 0 10px #64dbff66;
}

.area-tag, .gate-tag {
    padding: 0 16px;
    border-radius: 99px;
    line-height: 32px;
    font-size: 16px;
    letter-spacing: .06em;
    background: #ffbd4514;
    border: 1px solid #ffc86c5e;
}

.area-tag {
    max-width: 480px;
    font-family: 'Microsoft YaHei', 'PingFang SC', sans-serif;
    overflow: hidden;
    text-overflow: ellipsis;
}

.gate-tag {
    letter-spacing: .15em;
    color: color-mix(in srgb, var(--gate) 62%, white);
    background: color-mix(in srgb, var(--gate) 12%, #06071b);
    border-color: color-mix(in srgb, var(--gate) 55%, transparent);
}

[data-prestige="pandora_boxxx"] .gate-tag {
    letter-spacing: .1em;
    background: linear-gradient(112deg,
        color-mix(in srgb, var(--gate) 22%, #150e15),
        color-mix(in srgb, var(--gate) 10%, #130b12) 72%,
        color-mix(in srgb, var(--gate) 18%, #150e15));
    border-color: color-mix(in srgb, var(--gate) 65%, transparent);
    color: color-mix(in srgb, var(--gate) 56%, white);
    text-shadow: 0 1px 2px #09030a, 0 0 10px color-mix(in srgb, var(--gate) 38%, transparent);
    box-shadow: inset 0 1px 0 color-mix(in srgb, var(--gate) 28%, #fff3d620),
                0 2px 7px #080307a8,
                0 0 12px color-mix(in srgb, var(--gate) 16%, transparent);
}

[data-gate="pandora_last"] .gate-tag {
    background: linear-gradient(114deg, #f6c36e, #ffebbc 39%, #efb562 81%, #dfacc0);
    border-color: #ffe4aa;
    color: #370e17;
    letter-spacing: .12em;
    text-shadow: none;
    box-shadow: 0 0 15px #ed99363d, 3px 1px 9px #d16cff26;
}

[data-prestige="tsunagite"] .gate-tag {
    background: linear-gradient(116deg, #0c3650, #041b32 57%, #312342);
    letter-spacing: .1em;
    box-shadow: inset 0 1px 0 #c8faff29, 0 2px 8px #020d1fb3;
}

.dedication {
    padding: 0 1px 1px 15px;
    border-left: 1px solid #aff6ff80;
    font: italic 19px/1.1 Georgia, 'Times New Roman', serif;
    letter-spacing: .055em;
    color: #ffe3f8;
    text-shadow: 0 1px 3px #031126, 0 0 8px #190e35, 0 0 15px #ff90ed80;
}

[data-prestige="pandora_boxxx"] .dedication {
    border-left-color: #f3c47888;
    font: 700 17px/1.1 'Torus', sans-serif;
    letter-spacing: .18em;
    color: #ffe6b8;
    text-shadow: 0 1px 3px #12040a, 0 0 10px #c9463e66, 0 0 16px #ffb95c4d;
}

.prestige-rule {
    position: relative;
    flex: 1;
    height: 2px;
    margin-left: 6px;
    background: linear-gradient(90deg, #ffcb68, #d42442 54%, #f6384929);
}

[data-prestige="perfect_challenge"] .prestige-rule::after {
    content: '';
    position: absolute;
    top: -5px;
    right: 4px;
    width: 35px;
    height: 12px;
    transform: skewX(-35deg);
    background: repeating-linear-gradient(90deg, #ffb64d 0 6px, #3f0913 6px 10px);
}

[data-prestige="kaleidxscope"] .prestige-rule {
    max-width: 226px;
    background: linear-gradient(90deg, #79f5ff, #ae97ff 24%, #ffa2e7 50%, #ffde9777 76%, transparent);
    filter: drop-shadow(0 0 4px #ad81ff99);
}

[data-prestige="kaleidxscope"] .prestige-rule::after {
    content: '';
    position: absolute;
    inset: -5px 0 auto;
    margin: auto;
    width: 12px;
    height: 12px;
    transform: rotate(45deg);
    border: 2px solid #100c26;
    outline: 1px solid #f5dfff;
    background: var(--foil);
    box-shadow: 0 0 10px #ff77e4;
}

/* 阶梯翼托起杯盏，金线在杯心处中断。 */
[data-prestige="pandora_boxxx"] .prestige-rule {
    max-width: 228px;
    background: linear-gradient(90deg, #a4673b, #ffe4a9 21%, #af713a 36%, transparent 44% 56%, #c47f46 65%, #92243b 83%, transparent);
    filter: drop-shadow(0 1px 3px #ee983745);
}

[data-gate="pandora_last"] .prestige-rule {
    max-width: 184px;
}

[data-prestige="pandora_boxxx"] .prestige-rule::before,
[data-prestige="pandora_boxxx"] .prestige-rule::after {
    content: '';
    position: absolute;
    inset: -7px 0 auto;
    margin: auto;
    width: 52px;
    height: 16px;
    background: linear-gradient(#fff2c2, var(--edge) 47%, #995532 66%, #f7d391);
    clip-path: polygon(0 19%, 32% 19%, 40% 76%, 24% 76%, 19% 58%, 28% 58%, 25% 41%, 8% 41%,
                       0 19%, 100% 19%, 92% 41%, 75% 41%, 72% 58%, 81% 58%, 76% 76%, 60% 76%, 68% 19%);
}

[data-prestige="pandora_boxxx"] .prestige-rule::after {
    width: 16px;
    clip-path: polygon(0 0, 100% 0, 81% 49%, 58% 63%, 58% 81%, 83% 91%, 83% 100%, 17% 100%, 17% 91%, 42% 81%, 42% 63%, 19% 49%);
}

[data-prestige="tsunagite"] .prestige-rule {
    max-width: 148px;
    background: linear-gradient(90deg, #96efff, #e4ffff 23%, #87c5ff 39%, #ff92e8 66%, transparent);
    filter: drop-shadow(0 0 4px #6fccff80);
}

[data-prestige="tsunagite"] .prestige-rule::after {
    content: '';
    position: absolute;
    top: -8px;
    left: 32%;
    width: 32px;
    height: 18px;
    background: linear-gradient(121deg, #75edff 32%, #f6ffff 34% 49%, #b1acff 51% 64%, #ffa0ed 66%);
    clip-path: polygon(0 50%, 38% 38%, 67% 0, 59% 37%, 100% 50%, 59% 62%, 32% 100%, 40% 62%);
}

[data-prestige] .artist-line {
    margin-top: 20px;
    font-family: 'SEGA NewRodin', 'Microsoft YaHei', 'PingFang SC', sans-serif;
}

/* 保持曲绘 440 + 2 × 6 像素；内外高光均不占版面。 */
[data-prestige] .cover-frame {
    position: relative;
    background: linear-gradient(135deg, #ffd875, #d93848, #ffb347, #7a1224);
    box-shadow: inset 0 0 0 1px #ffe39d, 0 -8px 42px -10px #ff334c80, 0 6px 16px -10px #ffa537cc;
}

[data-prestige] .cover-frame::after {
    content: '';
    position: absolute;
    inset: 6px;
    border-radius: 24px;
    box-shadow: 0 0 0 2px #510717, inset 0 0 0 1px #fff2c6;
}

/* 外棱、斜切面和内侧台阶分别接光。所有反射都在原来的 6px 边内。 */
[data-prestige="kaleidxscope"] .cover-frame {
    background:
        radial-gradient(ellipse 117px 41px at 22px 3px, white, #afffff 24%, transparent),
        radial-gradient(ellipse 90px 46px at 96% 99%, white, #fff1c3 23%, transparent),
        conic-gradient(from -45deg, #93ffff, #6561c9 22deg, #172046 43deg, #8c85cf 69deg,
            #ffc9fa 81deg, #594e9f 98deg, #211740 126deg, #985ca3 158deg,
            #ffe6b8 180deg, #be91e0 198deg, #373976 228deg, #c39bff 257deg,
            #8be8ff 273deg, #3d4683 290deg, #243157 319deg, var(--gate));
    /* 色散收在 28px 列间距内，远处仍是原有的门色环境光。 */
    box-shadow:
        0 5px 10px -6px #030217, -9px -5px 26px -14px #4bf6ff8c,
        6px -6px 18px -10px #8a6cff96, 7px 4px 17px -10px #ff58d68a,
        -5px -8px 23px -4px #090e27d9,
        0 -7px 44px -10px var(--gate), 0 5px 22px -13px #c981ff;
}

[data-gate] .cover-frame::before {
    content: '';
    position: absolute;
    inset: 1px;
    border-radius: 29px;
}

[data-prestige="kaleidxscope"] .cover-frame::before {
    background:
        radial-gradient(ellipse 8px 100px at 0 37%, #d9ffff, #55e3ff96 26%, transparent),
        radial-gradient(ellipse 8px 82px at 100% 69%, #ffe3fc, #f98cde75 32%, transparent),
        radial-gradient(ellipse 74px 45px at 21px 2px, white, #97faff 15%, #2792be85 49%, transparent),
        radial-gradient(ellipse 57px 36px at 97% 99%, #fffde7, #ffc3909e 38%, transparent),
        linear-gradient(122deg, #42758c, #101833 9%, #497d99 19%, #bffbff 20%, #6466ae 23%,
            #100f30 35%, #141433 46%, #715f9f 56%, #f4d9ff 60%, #764e92 61%, #201739 67%,
            #0c1131 84%, #68548d 93%, #ffc297);
    box-shadow: inset 0 0 0 1px #06092354, inset 0 2px 2px #e3fbff35;
}

[data-gate] .cover-frame img {
    position: relative;
}

[data-prestige="kaleidxscope"] .cover-frame::after {
    box-shadow: 0 0 0 1.5px #05061a, 0 0 0 2.2px #d1dfff72, inset 0 0 0 1px #eaffff87;
}

/* 一圈车削外棱、斜面上的窄反光和贴着曲绘的暗槽共用 6px。 */
[data-prestige="pandora_boxxx"] .cover-frame {
    --rim: conic-gradient(from -45deg, #fff3bf, #af743a 20deg, #5d3827 38deg, #db9751 66deg,
        #ffedbd 84deg, #9f5d38 102deg, #3b1c20 129deg, #a4452a 155deg, #ffc275 180deg,
        #9b542e 207deg, #4e2822 228deg, #c98f52 252deg, #ffe4a2 272deg, #92532c 296deg,
        #503422 318deg, #fff3bf);
    --bevel: linear-gradient(121deg, #c88844, #54301f 7%, #1d1215 13%, #99613a 18%, #f6d796 20%,
        #784123 22%, #260f15 29%, #120d12 43%, #6b3924 52%, #edbf76 58%, #854329 59%,
        #32151a 64%, #110d10 78%, #4d1a1a 88%, #db7541);
    --groove: #11080b;
    box-shadow:
        0 6px 13px -5px #040203, -7px -6px 24px -13px #ffcb7e99, 7px 6px 20px -13px #ff522b96,
        0 -5px 35px -13px #d38c4e94, -10px 0 54px -13px #8c122f94;
}

[data-prestige="tsunagite"] .cover-frame {
    --rim: conic-gradient(from -45deg, #edffff, #61cefb 22deg, #185887 42deg, #89b1fa 67deg,
        #ffe6ff 84deg, #876dad 106deg, #232e59 132deg, #cc77c4 156deg, #ffe1fc 180deg,
        #c971b4 201deg, #5f4280 224deg, #9fb4fb 255deg, #b8feff 270deg, #3996c0 287deg,
        #174670 317deg, #edffff);
    --bevel: linear-gradient(121deg, #99ecff, #18415a 8%, #071e36 14%, #4b96b5 19%, #e9ffff 20%,
        #628eb5 23%, #08203a 30%, #0f203e 42%, #715986 53%, #ffddfc 58%, #a762a5 59%,
        #30254d 65%, #051b30 79%, #53376c 87%, #ff99d8);
    --groove: #021428;
    box-shadow:
        0 6px 13px -5px #010814, -7px -6px 24px -13px #77f6ffab, 7px 6px 21px -12px #ff6eda96,
        0 -5px 38px -12px #2bbce4a6, -10px 0 54px -13px #117bb78c;
}

[data-prestige="pandora_boxxx"] .cover-frame,
[data-prestige="tsunagite"] .cover-frame {
    background:
        radial-gradient(ellipse 108px 46px at 21px 3px, white, var(--glint-pearl) 19%, transparent),
        radial-gradient(ellipse 80px 40px at 97% 99%, white, var(--glint-right) 27%, transparent),
        var(--rim);
}

[data-prestige="pandora_boxxx"] .cover-frame::before,
[data-prestige="tsunagite"] .cover-frame::before {
    background:
        radial-gradient(ellipse 7px 89px at 0 37%, var(--glint-left), transparent),
        radial-gradient(ellipse 7px 73px at 100% 69%, var(--glint-right), transparent),
        radial-gradient(ellipse 73px 34px at 21px 2px, white, var(--glint-left) 25%, transparent),
        radial-gradient(ellipse 54px 32px at 97% 99%, #fff5ed, var(--glint-right) 25%, transparent),
        var(--bevel);
    box-shadow: inset 0 0 0 1px #05081369, inset 0 2px 2px #fffcf53b;
}

[data-prestige="pandora_boxxx"] .cover-frame::after,
[data-prestige="tsunagite"] .cover-frame::after {
    box-shadow: 0 0 0 1.5px var(--groove), 0 0 0 2.2px color-mix(in srgb, var(--ink) 55%, transparent),
                inset 0 0 0 1px color-mix(in srgb, var(--glint-pearl) 52%, transparent);
}

.bezel-light {
    position: absolute;
    z-index: 1;
    inset: 0;
    width: 100%;
    overflow: visible;
    pointer-events: none;
}

[data-prestige] .label-cjk, .chart-header .section-tag {
    font-family: 'Microsoft YaHei', 'PingFang SC', sans-serif;
}

[data-prestige] .star-head-sub {
    font-family: 'Torus', 'Microsoft YaHei', 'PingFang SC', sans-serif;
}

[data-prestige] .chip-name-seg {
    font: 700 17px/1 'Torus', sans-serif;
    letter-spacing: .07em;
}

.chart-header .section-tag {
    color: #480c1b;
    background: linear-gradient(105deg, #ffb14d, #ffe4a1);
    box-shadow: 0 0 0 1px #ffeda4, 0 0 12px #ffa6414d;
}

[data-prestige="kaleidxscope"] .section-tag {
    color: #1a1034;
    background: linear-gradient(105deg, #9df7ff, #d2c2ff, #ffcbf6);
    box-shadow: 0 0 0 1px #dcf9ff, 0 0 12px #a96bff66;
}

[data-prestige="pandora_boxxx"] .section-tag {
    color: #340d16;
    background: linear-gradient(109deg, #d89956, #ffeab9 42%, #e3ad67 90%);
    box-shadow: 0 0 0 1px #ffdfad, 0 0 14px #cb793845;
}

[data-prestige="tsunagite"] .section-tag {
    color: #031d38;
    background: linear-gradient(109deg, #78eaff, #d6fbff 44%, #f4bcf1);
    box-shadow: 0 0 0 1px #e1fbff, 0 0 14px #5bdcff52;
}

.chart-header .font-rodin {
    font-family: 'Torus', sans-serif;
    letter-spacing: .2em;
    color: var(--ink);
}

[data-prestige="kaleidxscope"] .chart-header .font-rodin::before {
    content: '';
    display: inline-block;
    width: 10px;
    height: 10px;
    margin: 0 14px 2px 3px;
    transform: rotate(45deg);
    background: var(--foil);
    box-shadow: 0 0 10px var(--gate);
}

.chart-header .flex-1 {
    background: var(--foil);
    opacity: .76;
}

[data-prestige] .mai-accent-rail {
    box-shadow: inset 0 1px 0 color-mix(in srgb, var(--edge) 20%, transparent), inset 0 -1px 0 #ff788e19;
}

[data-prestige] .mai-accent-rail::after {
    content: '';
    position: absolute;
    inset: auto 14px 0 14px;
    height: 1px;
    background: var(--foil);
    opacity: .25;
}

[data-prestige] .footer-text {
    color: var(--ink);
}

[data-prestige="kaleidxscope"] .footer-text {
    background: linear-gradient(95deg, #a8f7ff, #d2ccff, #ffedb0);
    background-clip: text;
    color: transparent;
    text-shadow: 0 0 10px #a9ffff40;
}

[data-prestige="pandora_boxxx"] .footer-text {
    color: #d5ac76;
    text-shadow: 0 0 9px #db864330;
}

[data-prestige="tsunagite"] .footer-text {
    background: linear-gradient(102deg, #88d6f4, #d6faff 45%, #f0b8e8);
    background-clip: text;
    color: transparent;
    text-shadow: 0 0 10px #8beaff33;
}
</style>
