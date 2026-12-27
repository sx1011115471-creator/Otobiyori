// BY @YUZUCREATION
"use strict";

const pubgId = 10906;
const games = overwolf.games;
const events = games.events;
const stateFile = overwolf.io.paths.localAppData + "\\Otobiyori\\pubg-match.json";

let tracking = false;
let registered = false;
let registering = false;
let session = 0;
let inMatch = null;
let writing = false;
let pendingWrite = false;

function publish() {
    if (inMatch === null) return;
    pendingWrite = true;
    if (writing) return;

    writing = true;
    pendingWrite = false;
    const state = JSON.stringify({ Version: 1, InMatch: inMatch, UpdatedAt: Date.now() });
    overwolf.io.writeFileContents(stateFile, state, overwolf.io.enums.eEncoding.UTF8, false, () => {
        writing = false;
        if (pendingWrite) publish();
    });
}

function setMatch(active) {
    if (inMatch === active) return;
    inMatch = active;
    publish();
}

function onPhase(phase) {
    switch (phase) {
        case "lobby":
        case "airfield":
            setMatch(false);
            break;
        case "aircraft":
            setMatch(true);
            break;
    }
}

function subscribe() {
    if (!tracking || registering || registered) return;
    registering = true;
    const currentSession = session;
    events.setRequiredFeatures(["phase", "match"], result => {
        if (currentSession !== session) return;
        registering = false;
        registered = result.success;
        if (!registered) return;

        events.getInfo(result => {
            if (currentSession === session && result.success && inMatch === null) {
                onPhase(result.res?.game_info?.phase);
            }
        });
    });
}

function onGame(game) {
    const running = game?.classId === pubgId && game.isRunning === true;
    if (running === tracking) return;

    tracking = running;
    session++;
    registered = registering = false;
    if (tracking) {
        inMatch = null;
        subscribe();
    } else {
        setMatch(false);
    }
}

events.onInfoUpdates2.addListener(update => {
    if (tracking) onPhase(update.info?.game_info?.phase);
});
events.onNewEvents.addListener(update => {
    if (tracking && update.events.some(event => event.name === "matchSummary")) {
        setMatch(false);
    }
});
events.onError.addListener(() => {
    registered = false;
});
games.onGameInfoUpdated.addListener(update => {
    if (update.runningChanged || update.gameChanged) onGame(update.gameInfo);
});
const initialSession = session;
games.getRunningGameInfo2(result => {
    if (result.success && initialSession === session) onGame(result.gameInfo ?? result);
});
setInterval(() => {
    if (registered) publish();
    else subscribe();
}, 2500);
