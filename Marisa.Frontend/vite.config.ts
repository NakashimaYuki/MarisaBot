import fs from 'node:fs';
import path from 'node:path';
import {defineConfig, Plugin} from 'vite';
import vue from '@vitejs/plugin-vue';

/**
 * Keeps dist/js and top-level generated files in dist/assets clean when
 * emptyOutDir is false (preserving static asset subdirectories such as
 * dist/assets/maimai and dist/assets/chunithm).
 */
function cleanStaleHashedOutputs(): Plugin {
    return {
        name: 'clean-stale-hashed-outputs',
        apply: 'build',
        buildStart() {
            const distRoot = path.resolve(__dirname, 'dist');
            const jsDir = path.join(distRoot, 'js');
            if (fs.existsSync(jsDir)) {
                for (const entry of fs.readdirSync(jsDir, {withFileTypes: true})) {
                    if (entry.isFile()) {
                        fs.unlinkSync(path.join(jsDir, entry.name));
                    }
                }
            }

            const assetsDir = path.join(distRoot, 'assets');
            if (fs.existsSync(assetsDir)) {
                for (const entry of fs.readdirSync(assetsDir, {withFileTypes: true})) {
                    if (!entry.isFile()) continue;
                    if (/\.(css|js|map|woff2|woff|otf|ttf)$/i.test(entry.name)) {
                        fs.unlinkSync(path.join(assetsDir, entry.name));
                    }
                }
            }
        },
    };
}

// https://vitejs.dev/config/
export default defineConfig({
    plugins: [vue(), cleanStaleHashedOutputs()],
    resolve: {
        alias: {
            '@': '/src',
        }
    },
    build: {
        emptyOutDir: false,
        rollupOptions: {
            output: {
                entryFileNames: 'js/[name]-[hash].js',
                chunkFileNames: 'js/[name]-[hash].js',
                assetFileNames: 'assets/[name]-[hash].[ext]',
            },
        },
    },
});
