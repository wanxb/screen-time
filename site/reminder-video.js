for (const preview of document.querySelectorAll("[data-reminder-video]")) {
  const video = preview.querySelector("video");
  const sound = preview.querySelector("button");
  sound.hidden = false;

  video.addEventListener("volumechange", () => {
    sound.setAttribute("aria-pressed", String(!video.muted));
    sound.textContent = video.muted ? "声音关闭" : "声音开启";
  });

  sound.addEventListener("click", () => {
    video.muted = !video.muted;
    // Use the same user gesture to recover if the browser blocked autoplay.
    if (!video.muted) video.play().catch(() => { video.muted = true; });
  });

  let visible = false;
  function updatePlayback() {
    if (visible && !document.hidden) {
      video.play().catch(() => {
        // Keep the poster available when autoplay is blocked or the clip is unavailable.
      });
    } else {
      // Each return to the preview starts silently, even if sound was enabled earlier.
      video.muted = true;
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
