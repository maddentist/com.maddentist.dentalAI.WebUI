let session = null;

window.yoloInterop = {
    async loadModel(modelUrl) {
        if (session) return true;
        // Prefer WebGPU (DX12 / Adreno on SQ3 in Edge/Chrome), fall back to WASM CPU
        const providers = navigator.gpu ? ['webgpu', 'wasm'] : ['wasm'];
        session = await ort.InferenceSession.create(modelUrl, {
            executionProviders: providers,
            graphOptimizationLevel: 'all'
        });
        console.log('ONNX Runtime Web ready. Providers:', providers);
        return true;
    },

    /**
     * Loads a file selected via <InputFile> or <input type="file"> onto the target canvas.
     */
    async drawFileToCanvas(inputFileElement, canvasElement) {
        const file = inputFileElement.files?.[0];
        if (!file) return false;

        const bitmap = await createImageBitmap(file);
        canvasElement.width = bitmap.width;
        canvasElement.height = bitmap.height;

        const ctx = canvasElement.getContext('2d');
        ctx.drawImage(bitmap, 0, 0);
        bitmap.close();
        return true;
    },

    /**
     * Runs YOLO11 ONNX inference directly from an HTMLCanvasElement.
     * Returns an array of { classId, score, x1, y1, x2, y2 } in original canvas coordinates.
     */
    async detectFromCanvas(
        canvasElement,
        inputSize = 416,
        numClasses = 4,
        confThreshold = 0.25,
        iouThreshold = 0.45
    ) {
        if (!session) throw new Error('Model not loaded. Call loadModel() first.');

        const origW = canvasElement.width;
        const origH = canvasElement.height;
        if (origW === 0 || origH === 0) return [];

        // 1. Letterbox-resize onto an offscreen canvas (matching Ultralytics padding color 114)
        const scale = Math.min(inputSize / origW, inputSize / origH);
        const newW = Math.round(origW * scale);
        const newH = Math.round(origH * scale);
        const padX = Math.floor((inputSize - newW) / 2);
        const padY = Math.floor((inputSize - newH) / 2);

        const offscreen = document.createElement('canvas');
        offscreen.width = inputSize;
        offscreen.height = inputSize;
        const octx = offscreen.getContext('2d');
        octx.fillStyle = 'rgb(114, 114, 114)';
        octx.fillRect(0, 0, inputSize, inputSize);
        octx.drawImage(canvasElement, padX, padY, newW, newH);

        // 2. Build CHW float32 tensor [1, 3, inputSize, inputSize] normalized to [0, 1]
        const { data: rgba } = octx.getImageData(0, 0, inputSize, inputSize);
        const area = inputSize * inputSize;
        const chw = new Float32Array(3 * area);

        for (let i = 0; i < area; i++) {
            const p = i * 4;
            chw[i] = rgba[p] / 255.0;                // R
            chw[i + area] = rgba[p + 1] / 255.0;     // G
            chw[i + 2 * area] = rgba[p + 2] / 255.0; // B
        }

        // 3. Run ONNX inference
        const inputName = session.inputNames[0];
        const tensor = new ort.Tensor('float32', chw, [1, 3, inputSize, inputSize]);
        const results = await session.run({ [inputName]: tensor });
        const output = results[session.outputNames[0]];
        const outData = output.data;
        const numAnchors = output.dims[2]; // [1, 4 + numClasses, numAnchors]

        // 4. Decode detections back to original radiograph coordinates
        const raw = [];
        for (let i = 0; i < numAnchors; i++) {
            let bestClass = -1;
            let bestScore = confThreshold;

            for (let c = 0; c < numClasses; c++) {
                const score = outData[(4 + c) * numAnchors + i];
                if (score > bestScore) {
                    bestScore = score;
                    bestClass = c;
                }
            }
            if (bestClass < 0) continue;

            const cx = outData[0 * numAnchors + i];
            const cy = outData[1 * numAnchors + i];
            const bw = outData[2 * numAnchors + i];
            const bh = outData[3 * numAnchors + i];

            const x1 = Math.max(0, Math.min(origW, (cx - bw / 2 - padX) / scale));
            const y1 = Math.max(0, Math.min(origH, (cy - bh / 2 - padY) / scale));
            const x2 = Math.max(0, Math.min(origW, (cx + bw / 2 - padX) / scale));
            const y2 = Math.max(0, Math.min(origH, (cy + bh / 2 - padY) / scale));

            if (x2 > x1 && y2 > y1) {
                raw.push({ classId: bestClass, score: bestScore, x1, y1, x2, y2 });
            }
        }

        // 5. Class-aware Non-Maximum Suppression (NMS)
        raw.sort((a, b) => b.score - a.score);
        const kept = [];
        for (const d of raw) {
            const overlaps = kept.some(k => k.classId === d.classId && computeIoU(k, d) > iouThreshold);
            if (!overlaps) kept.push(d);
        }

        return kept;
    },

    /**
     * Optional: draw the detected boxes directly onto the same canvas.
     */
    drawDetections(canvasElement, detections, classNames) {
        const colors = ['#FFA500', '#FF3B30', '#00BFFF', '#FF00FF'];
        const ctx = canvasElement.getContext('2d');
        const fontSize = Math.max(14, Math.round(canvasElement.width / 65));

        ctx.lineWidth = Math.max(2, Math.round(canvasElement.width / 350));
        ctx.font = `bold ${fontSize}px sans-serif`;

        for (const d of detections) {
            const color = colors[d.classId % colors.length];
            const label = `${classNames[d.classId] ?? d.classId} ${Math.round(d.score * 100)}%`;

            ctx.strokeStyle = color;
            ctx.strokeRect(d.x1, d.y1, d.x2 - d.x1, d.y2 - d.y1);

            ctx.fillStyle = color;
            ctx.fillText(label, d.x1, Math.max(fontSize, d.y1 - 6));
        }
    }
};

function computeIoU(a, b) {
    const ix1 = Math.max(a.x1, b.x1);
    const iy1 = Math.max(a.y1, b.y1);
    const ix2 = Math.min(a.x2, b.x2);
    const iy2 = Math.min(a.y2, b.y2);

    const inter = Math.max(0, ix2 - ix1) * Math.max(0, iy2 - iy1);
    const areaA = (a.x2 - a.x1) * (a.y2 - a.y1);
    const areaB = (b.x2 - b.x1) * (b.y2 - b.y1);
    const union = areaA + areaB - inter;
    return union > 0 ? inter / union : 0;
}