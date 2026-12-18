for (const preview of document.querySelectorAll("[data-reminder-video]")) {
  const video = preview.querySelector("video");
  const output = preview.querySelector("canvas");
  const poster = preview.querySelector("img");
  const context = output.getContext("2d");
  const buffer = document.createElement("canvas");
  const decoder = buffer.getContext("2d", { willReadFrequently: true });
  if (!context || !decoder || !video.requestVideoFrameCallback) continue;

  let cutout;
  let frameRequest = null;
  function renderFrame() {
    frameRequest = null;
    if (!cutout) {
      buffer.width = video.videoWidth;
      buffer.height = video.videoHeight;
      output.width = buffer.width / 2;
      output.height = buffer.height;
      cutout = context.createImageData(output.width, output.height);
    }

    // H.264 carries the RGB image on the left and its grayscale opacity on the right.
    decoder.drawImage(video, 0, 0);
    const { data } = decoder.getImageData(0, 0, buffer.width, buffer.height);
    const stride = output.width * 4;
    for (let row = 0; row < output.height; row++) {
      const targetRow = row * stride;
      const sourceRow = targetRow * 2;
      for (let pixel = 0; pixel < stride; pixel += 4) {
        const source = sourceRow + pixel;
        const target = targetRow + pixel;
        cutout.data[target] = data[source];
        cutout.data[target + 1] = data[source + 1];
        cutout.data[target + 2] = data[source + 2];
        const opacity = data[source + stride];
        // H.264 can nudge near-white matte pixels below 255. Restore an opaque coat while retaining soft fur edges.
        cutout.data[target + 3] = opacity < 8 ? 0 : opacity >= 235 ? 255 : opacity;
      }
    }
    context.putImageData(cutout, 0, 0);
    poster.hidden = true;
    output.hidden = false;
    scheduleFrame();
  }

  function scheduleFrame() {
    if (!video.paused && frameRequest === null) {
      frameRequest = video.requestVideoFrameCallback(renderFrame);
    }
  }

  video.addEventListener("playing", scheduleFrame);
  video.addEventListener("pause", () => {
    if (frameRequest === null) return;
    video.cancelVideoFrameCallback(frameRequest);
    frameRequest = null;
  });
  video.addEventListener("error", () => {
    output.hidden = true;
    poster.hidden = false;
  });

  let visible = false;
  function updatePlayback() {
    // Decode animation frames only while the example is visible to the reader.
    if (visible && !document.hidden) {
      video.play().catch(() => {
        // Keep the poster available when autoplay is blocked or the clip is unavailable.
      });
    } else {
      video.pause();
    }
  }

  const observer = new IntersectionObserver(([entry]) => {
    visible = entry.intersectionRatio >= 0.5;
    updatePlayback();
  }, { threshold: 0.5 });
  observer.observe(preview);
  document.addEventListener("visibilitychange", updatePlayback);
}
