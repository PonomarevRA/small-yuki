namespace SmallYuki.Mcp;

/// <summary>
/// Contains the fixed offline fishing-game renderer. Model subchats may describe the game, but never provide its
/// executable HTML, SVG, CSS, or JavaScript.
/// </summary>
internal static class FishingGameTemplate
{
    /// <summary>Returns accessible markup with all graphics embedded as a local inline SVG scene.</summary>
    public static string Markup(string title) => $$"""
        <section class="game-panel" aria-labelledby="game-heading">
          <div class="game-heading-row">
            <div><p class="eyebrow">Автономная мини-игра</p><h2 id="game-heading">{{title}}</h2></div>
            <button id="reset-button" class="secondary game-reset" type="button">Сбросить</button>
          </div>
          <dl class="game-stats" aria-label="Статистика игры">
            <div><dt>Уловы</dt><dd id="score">0</dd></div>
            <div><dt>Рекорд</dt><dd id="best-score">0</dd></div>
            <div><dt>Забросы</dt><dd id="casts">0</dd></div>
          </dl>
          <div id="fishing-scene" class="fishing-scene" data-state="idle" role="img" aria-label="Пруд с лодкой, поплавком и рыбой">
            <svg viewBox="0 0 640 360" aria-hidden="true" focusable="false">
              <defs>
                <linearGradient id="sky" x1="0" x2="0" y1="0" y2="1"><stop stop-color="#b9e4ff"/><stop offset="1" stop-color="#eef9ff"/></linearGradient>
                <linearGradient id="water" x1="0" x2="0" y1="0" y2="1"><stop stop-color="#2d9dcc"/><stop offset="1" stop-color="#07527b"/></linearGradient>
              </defs>
              <rect width="640" height="220" fill="url(#sky)"/>
              <circle cx="540" cy="56" r="30" fill="#ffd978"/>
              <path d="M0 178C90 145 155 202 255 174S438 145 640 178V220H0Z" fill="#88cda0"/>
              <rect y="205" width="640" height="155" fill="url(#water)"/>
              <path class="water-line" d="M0 246Q70 226 140 246T280 246T420 246T560 246T700 246" fill="none"/>
              <path class="water-line water-line-two" d="M-30 298Q50 278 130 298T290 298T450 298T610 298T750 298" fill="none"/>
              <g class="boat"><path d="M80 207h150l-28 38H108z" fill="#85512e"/><path d="M143 156h7v52h-7z" fill="#55331f"/><path d="M150 160l51 31h-51z" fill="#f5f0dc"/></g>
              <path id="fishing-line" class="fishing-line" d="M187 176C250 183 314 205 388 249"/>
              <g id="float" class="float"><ellipse cx="389" cy="253" rx="16" ry="5" fill="#06415f" opacity=".35"/><path d="M384 231h10l7 22h-24z" fill="#ffdf3e"/><path d="M384 231h10v12h-10z" fill="#ff6c62"/></g>
              <g id="fish" class="fish"><path d="M449 274c22-18 48-18 67 0-19 18-45 18-67 0z" fill="#ffb34a"/><path d="M510 274l21-18v36z" fill="#f28c3d"/><circle cx="469" cy="270" r="3" fill="#182a43"/><path d="M480 283q11 8 21 0" fill="none" stroke="#ce6e35" stroke-width="3" stroke-linecap="round"/></g>
              <text id="fish-label" x="448" y="330" fill="#f4fbff" font-size="18" font-family="system-ui, sans-serif"></text>
            </svg>
          </div>
          <p id="game-status" class="game-status" aria-live="polite">Нажмите «Забросить», чтобы начать.</p>
          <div class="game-actions" aria-label="Управление игрой">
            <button id="cast-button" type="button">Забросить</button>
            <button id="reel-button" type="button" class="secondary" disabled>Подсечь</button>
          </div>
          <p class="muted game-help">Клюёт — сразу нажмите «Подсечь». Игра работает без сети и сохраняет рекорд только в этом браузере.</p>
        </section>
        """;

    /// <summary>Returns the complete local state machine; no external requests, modules, or dependencies are used.</summary>
    public static string JavaScript(string projectName) => $$"""
        (() => {
          const storageKey = "small-yuki-fishing-game:{{projectName}}";
          const fish = [
            { name: "Окунь", points: 1 },
            { name: "Карась", points: 2 },
            { name: "Щука", points: 3 }
          ];
          const scene = document.querySelector("#fishing-scene");
          const status = document.querySelector("#game-status");
          const score = document.querySelector("#score");
          const bestScore = document.querySelector("#best-score");
          const casts = document.querySelector("#casts");
          const castButton = document.querySelector("#cast-button");
          const reelButton = document.querySelector("#reel-button");
          const fishLabel = document.querySelector("#fish-label");
          let state = "idle";
          let biteTimer;
          let progress = readProgress();

          function readProgress() {
            try {
              const saved = JSON.parse(localStorage.getItem(storageKey) || "{}");
              return { score: Number(saved.score) || 0, best: Number(saved.best) || 0, casts: Number(saved.casts) || 0 };
            } catch { return { score: 0, best: 0, casts: 0 }; }
          }

          // Browser privacy settings may deny storage. The game itself stays playable without a saved record.
          function saveProgress() { try { localStorage.setItem(storageKey, JSON.stringify(progress)); } catch { } }

          function render(message) {
            scene.dataset.state = state;
            score.textContent = String(progress.score);
            bestScore.textContent = String(progress.best);
            casts.textContent = String(progress.casts);
            status.textContent = message;
            castButton.disabled = state !== "idle";
            reelButton.disabled = state !== "bite";
          }

          function startCast() {
            state = "waiting";
            progress.casts += 1;
            fishLabel.textContent = "";
            saveProgress();
            render("Поплавок на воде. Ждём поклёвку…");
            biteTimer = window.setTimeout(startBite, 900 + Math.floor(Math.random() * 1400));
          }

          function startBite() {
            state = "bite";
            render("Клюёт! Нажмите «Подсечь».");
          }

          function reel() {
            if (state !== "bite") return;
            window.clearTimeout(biteTimer);
            const caught = Math.random() > 0.22;
            if (!caught) {
              state = "idle";
              fishLabel.textContent = "Сошла";
              render("Рыба сошла. Попробуйте ещё раз.");
              return;
            }

            const prize = fish[Math.floor(Math.random() * fish.length)];
            progress.score += prize.points;
            progress.best = Math.max(progress.best, progress.score);
            saveProgress();
            state = "caught";
            fishLabel.textContent = prize.name;
            render(`Улов: ${prize.name} +${prize.points}. Нажмите «Забросить», чтобы продолжить.`);
            window.setTimeout(() => { if (state === "caught") { state = "idle"; render("Можно сделать новый заброс."); } }, 1100);
          }

          function reset() {
            window.clearTimeout(biteTimer);
            progress = { score: 0, best: 0, casts: 0 };
            try { localStorage.removeItem(storageKey); } catch { }
            state = "idle";
            fishLabel.textContent = "";
            render("Прогресс сброшен. Нажмите «Забросить», чтобы начать.");
          }

          castButton.addEventListener("click", startCast);
          reelButton.addEventListener("click", reel);
          document.querySelector("#reset-button").addEventListener("click", reset);
          render("Нажмите «Забросить», чтобы начать.");
        })();
        """;

    /// <summary>Extends the shared local static-app styles with responsive SVG-game states.</summary>
    public const string Styles = """
        .game-panel { display: grid; gap: 18px; } .game-heading-row, .game-actions { display: flex; align-items: center; justify-content: space-between; gap: 12px; } .game-heading-row .eyebrow { margin: 0 0 5px; }
        .game-reset { min-height: 44px; } .game-stats { display: grid; grid-template-columns: repeat(3, 1fr); gap: 10px; margin: 0; } .game-stats div { padding: 11px; border: 1px solid #dbe4f1; border-radius: 10px; background: #f8fbff; } .game-stats dt { color: #5b6c80; font-size: .78rem; } .game-stats dd { margin: 3px 0 0; color: #12314e; font-size: 1.35rem; font-weight: 780; }
        .fishing-scene { overflow: hidden; border: 1px solid #bad9ec; border-radius: 14px; background: #dff4ff; } .fishing-scene svg { display: block; width: 100%; height: auto; } .water-line { stroke: #9ee8fa; stroke-width: 3; opacity: .7; } .water-line-two { opacity: .45; } .fishing-line { fill: none; stroke: #4b3b2b; stroke-width: 2; stroke-dasharray: 3 3; } .float { transform-origin: 389px 253px; } .fish { opacity: 0; transform: translateX(38px); transform-origin: 480px 274px; transition: opacity .18s ease, transform .18s ease; }
        .fishing-scene[data-state="waiting"] .float { animation: float-bob 1.3s ease-in-out infinite; } .fishing-scene[data-state="bite"] .float { animation: float-bite .32s ease-in-out infinite; } .fishing-scene[data-state="bite"] .fish, .fishing-scene[data-state="caught"] .fish { opacity: 1; transform: translateX(0); } .fishing-scene[data-state="caught"] .fish { transform: translate(-66px, -94px) rotate(-12deg); }
        .game-status { min-height: 1.55em; margin: 0; padding: 11px 12px; border-left: 3px solid #1a84af; border-radius: 0 8px 8px 0; background: #eef9ff; color: #17465e; line-height: 1.45; } .game-actions button { min-height: 44px; } .game-help { margin: 0; font-size: .88rem; line-height: 1.45; }
        button:focus-visible { outline: 3px solid #ffd35d; outline-offset: 3px; } @keyframes float-bob { 50% { transform: translateY(7px); } } @keyframes float-bite { 50% { transform: translateY(15px); } }
        @media (max-width: 520px) { .game-heading-row, .game-actions { align-items: stretch; flex-direction: column; } .game-actions button { width: 100%; } .game-stats { gap: 7px; } .game-stats div { padding: 9px; } }
        @media (prefers-reduced-motion: reduce) { *, *::before, *::after { animation-duration: .01ms !important; animation-iteration-count: 1 !important; scroll-behavior: auto !important; transition-duration: .01ms !important; } }
        """;
}
