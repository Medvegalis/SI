const buzzerCountdown = document.getElementById('buzzerCountdown');
let buzzerGoTimer;

function showBuzzerText(text) {
    clearTimeout(buzzerGoTimer);
    buzzerCountdown.textContent = text;
    buzzerCountdown.hidden = text === '';
}
const board = document.getElementById('reactHost');
let buzzDeltas = [];

function showBuzzDeltas() {
    board.querySelectorAll('.gamePlayers > li').forEach((player, index) => {
        const name = player.querySelector('.playerInfo .name');
        if (!name) {
            return;
        }

        if (buzzDeltas[index]) {
            name.dataset.buzzDelta = buzzDeltas[index];
        } else {
            delete name.dataset.buzzDelta;
        }
    });
}

// The board can replace player cards when it updates scores or highlights the winner.
new MutationObserver(showBuzzDeltas).observe(board, { childList: true, subtree: true });

window.chrome.webview.addEventListener('message', function (event) {
    if (event.data.type === 'buzzerCountdown') {
        showBuzzerText(event.data.seconds || '');
    } else if (event.data.type === 'buzzerGo') {
        showBuzzerText('GO');
        buzzerGoTimer = setTimeout(() => showBuzzerText(''), 1000);
    } else if (event.data.type === 'buzzDeltas') {
        buzzDeltas = event.data.deltas;
        showBuzzDeltas();
    }
});

try {
    sigame.run('reactHost', {
        selectQuestion: function (themeIndex, questionIndex) {
            window.chrome.webview.postMessage({ type: 'selectQuestion', themeIndex: themeIndex, questionIndex: questionIndex });

            return new Promise(function (resolve) {
                resolve(true);
            });
        },
        deleteTheme: function (themeIndex) {
            window.chrome.webview.postMessage({ type: 'deleteTheme', themeIndex: themeIndex });

            return new Promise(function (resolve) {
                resolve(true);
            });
        },
        sendAnswer: function (answer) {
            window.chrome.webview.postMessage({ type: 'sendAnswer', answer: answer });

            return new Promise(function (resolve) {
                resolve(true);
            });
        },
        selectPlayer: function (playerIndex) {
            window.chrome.webview.postMessage({ type: 'selectPlayer', playerIndex: playerIndex });

            return new Promise(function (resolve) {
                resolve(true);
            });
        },
        mediaLoaded: function () { }
    });

    window.chrome.webview.postMessage({ type: 'loaded' });
} catch (e) {
    window.chrome.webview.postMessage({ type: 'loadError', error: e });
}

window.addEventListener('click', function (e) {
    const option = e.target.closest('.answerOption');

    if (option) {
        return;
    }

    window.chrome.webview.postMessage({ type: 'move' });
});

window.addEventListener('keydown', function (e) {
    if (!e.repeat) {
        window.chrome.webview.postMessage({ type: 'keyPressed', key: e.key });
    }
});
