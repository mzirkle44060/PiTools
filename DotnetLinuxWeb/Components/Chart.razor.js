// Shows the values at the pointer, in all charts of the page at once, because they share the same times.
export function start(chart) {
    const frame = chart.querySelector('.frame');
    const plot = chart.querySelector('.plot');
    let shown = null;

    // Read from the page each time, because the values are replaced now and then.
    const times = () => frame.dataset.times.split('|');

    function show(index, withTip) {
        const all = times();
        const cross = plot.querySelector('.cross');
        const tip = plot.querySelector('.tip');
        shown = index;
        cross.hidden = index === null;
        tip.hidden = index === null || !withTip;
        if (index === null)
            return;
        const left = (index + 0.5) / all.length;
        cross.style.left = `${100 * left}%`;
        if (!withTip)
            return;
        const lines = [document.createElement('div')];
        lines[0].textContent = all[index];
        lines[0].style.color = 'var(--bs-secondary-color)';
        for (const series of plot.querySelectorAll('.values')) {
            const line = document.createElement('div');
            const value = document.createElement('strong');
            value.textContent = series.dataset.values.split('|')[index] || 'Not recorded';
            if (series.dataset.name) {
                const key = document.createElement('span');
                key.style.cssText = `display:inline-block;width:0.8rem;margin-right:0.35rem;vertical-align:middle;border-top:2px solid var(--${series.dataset.color})`;
                line.append(key, value, ` ${series.dataset.name}`);
            } else {
                line.append(value);
            }
            lines.push(line);
        }
        tip.replaceChildren(...lines);
        // Beside the pointer, on the side that has room.
        tip.style.left = left < 0.5 ? `calc(${100 * left}% + 0.6rem)` : 'auto';
        tip.style.right = left < 0.5 ? 'auto' : `calc(${100 * (1 - left)}% + 0.6rem)`;
    }

    const tell = index => document.dispatchEvent(new CustomEvent('chart-point', { detail: { index, from: chart } }));

    const listen = event => {
        if (!chart.isConnected)
            document.removeEventListener('chart-point', listen);
        else
            show(event.detail.index, event.detail.from === chart);
    };
    document.addEventListener('chart-point', listen);

    plot.addEventListener('pointermove', event => {
        const box = plot.getBoundingClientRect();
        const count = times().length;
        tell(Math.min(count - 1, Math.max(0, Math.floor((event.clientX - box.left) / box.width * count))));
    });
    plot.addEventListener('pointerleave', () => tell(null));
    frame.addEventListener('blur', () => tell(null));
    frame.addEventListener('keydown', event => {
        const count = times().length;
        const steps = { ArrowLeft: -1, ArrowRight: 1, PageUp: -10, PageDown: 10, Home: -count, End: count };
        if (event.key in steps) {
            event.preventDefault();
            tell(Math.min(count - 1, Math.max(0, (shown ?? count) + steps[event.key])));
        } else if (event.key === 'Escape') {
            tell(null);
        }
    });
}
