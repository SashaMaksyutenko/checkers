//signalradapte.js////
(function () {
    let signalRReady = false;
    let pendingIo = null;

    const script = document.createElement('script');
    script.src = 'https://cdnjs.cloudflare.com/ajax/libs/microsoft-signalr/8.0.0/signalr.min.js';
    script.onload = function () { signalRReady = true; if (pendingIo) pendingIo(); };
    document.head.appendChild(script);

    window.io = function () {
        let connection = null;
        const handlers = {};
        let connected = false;
        const queue = [];
        let _retryTimer = null;
        let _isBuilding = false;

        function on(event, callback) {
            if (!handlers[event]) handlers[event] = [];
            handlers[event].push(callback);
        }
        function trigger(event) {
            var args = Array.prototype.slice.call(arguments, 1);
            (handlers[event] || []).forEach(function(cb) { cb.apply(null, args); });
        }
        function flushQueue() {
            var pending = queue.splice(0);
            pending.forEach(function(item) { invokeMethod(item.event, item.args); });
        }

        var serverEvents = [
            'startGamebySocket', 'resumeGame', 'opponentReconnected',
            'joinedRoom', 'opponentMove', 'opponentMove_click',
            'updatetimer', 'giveup', 'toggleuser',
            'playerDisconnected', 'opponentDisconnected',
            'active_status', 'sendEmoji', 'nameTaken', 'waitingGroupMember',
            'gameExpired', 'bothPlayersReady'
        ];

        function buildConnection() {
            if (_isBuilding) return;
            _isBuilding = true;

            // Kill old connection silently
            if (connection) {
                try { connection.stop(); } catch(e) {}
                connection = null;
            }

            try {
                connection = new signalR.HubConnectionBuilder()
                    .withUrl('/checkers-hub')
                    .withAutomaticReconnect({
                        nextRetryDelayInMilliseconds: function(ctx) {
                            return [0, 1000, 2000, 5000, 5000][Math.min(ctx.previousRetryCount, 4)];
                        }
                    })
                    .configureLogging(signalR.LogLevel.Warning)
                    .build();

                serverEvents.forEach(function(evt) {
                    connection.on(evt, function() {
                        var args = Array.prototype.slice.call(arguments);
                        trigger.apply(null, [evt].concat(args));
                    });
                });

                connection.onreconnecting(function(error) {
                    console.warn('⚠️ SignalR reconnecting...', error && error.message || '');
                    connected = false;
                    window._signalrNeedsReload = true;
                    trigger('reconnecting', { reason: error && error.message || 'Connection lost' });
                });

                connection.onreconnected(function(connectionId) {
                    console.log('✅ SignalR reconnected, id:', connectionId);
                    connected = true;
                    stopRetry();
                    // Auto-reload page after pool restart - guarantees clean game state
                    var gameEnded = false;
                    try { gameEnded = sessionStorage.getItem('gameEnded') === '1'; } catch(e) {}
                    if (window._signalrNeedsReload && !gameEnded) {
                        console.log('🔄 Auto-reloading page after pool restart...');
                        location.reload();
                        return;
                    }
                    trigger('reconnected');
                    trigger('connect');
                    flushQueue();
                });

                // IIS pool restart: process dies → onclose (not onreconnecting)
                connection.onclose(function(error) {
                    console.error('❌ SignalR closed:', error && error.message || '');
                    connected = false;
                    connection = null;
                    _isBuilding = false;
                    window._signalrNeedsReload = true;
                    trigger('disconnect', { permanent: false });
                    startRetry();
                });

                connection.start()
                    .then(function() {
                        connected = true;
                        _isBuilding = false;
                        stopRetry();
                        console.log('✅ SignalR connected');
                        // Auto-reload if we were disconnected before (pool restart)
                        var gameEnded = false;
                        try { gameEnded = sessionStorage.getItem('gameEnded') === '1'; } catch(e) {}
                        if (window._signalrNeedsReload && !gameEnded) {
                            console.log('🔄 Auto-reloading page after reconnect...');
                            location.reload();
                            return;
                        }
                        trigger('connect');
                        flushQueue();
                    })
                    .catch(function(err) {
                        console.warn('SignalR start failed:', err.message);
                        _isBuilding = false;
                        connection = null;
                        startRetry();
                    });
            } catch(e) {
                console.error('buildConnection error:', e);
                _isBuilding = false;
                connection = null;
                startRetry();
            }
        }

        function startRetry() {
            if (_retryTimer) return;
            _isBuilding = false;
            console.log('🔄 Retry loop started (every 3s)');
            _retryTimer = setInterval(function() {
                if (connected) { stopRetry(); return; }
                console.log('🔄 Attempting reconnect...');
                buildConnection();
            }, 3000);
        }

        function stopRetry() {
            if (_retryTimer) {
                clearInterval(_retryTimer);
                _retryTimer = null;
            }
            _isBuilding = false;
        }

        if (signalRReady) buildConnection();
        else pendingIo = buildConnection;

        function invokeMethod(event, args) {
            if (!connection) {
                if (event === 'joinGame' || event === 'groupGame')
                    queue.push({ event: event, args: args });
                return;
            }

            if (event === 'joinGame' && args.length === 1 && args[0].player) {
                var w = args[0]; var p = w.player;
                connection.invoke('JoinGame', {
                    PlayerName: w.playerName || '',
                    TokenId: p.TokenId || p.tokenId || '',
                    EntityId: String(p.entityId || p.EntityId || ''),
                    ConnectionId: '',
                    CountryName: p.CountryName || p.countryName || '',
                    Status: String(p.Status || p.status || ''),
                    BetUsd: Number(p.betUsd || p.BetUsd || 0),
                    GameID: Number(p.gameID || p.GameID || 2),
                    GamesEntryID: Number(p.games_entryID || p.GamesEntryID || p.gamesEntryID || 0),
                    PrizeUSD: Number(p.prizeUSD || p.PrizeUSD || 0),
                    IsBot: Number(w.isBot || 0),
                }).catch(function(err) { console.error('JoinGame error:', err); });
                return;
            }

            if (event === 'groupGame' && args.length === 1 && args[0].player) {
                var w = args[0]; var p = w.player;
                connection.invoke('GroupGame', {
                    PlayerName: w.playerName || '',
                    TokenId: p.TokenId || p.tokenId || '',
                    EntityId: String(p.entityId || p.EntityId || ''),
                    ConnectionId: '',
                    CountryName: p.CountryName || p.countryName || '',
                    Status: String(p.Status || p.status || ''),
                    BetUsd: Number(p.betUsd || p.BetUsd || 0),
                    GameID: Number(p.gameID || p.GameID || 2),
                    GamesEntryID: Number(p.games_entryID || p.GamesEntryID || p.gamesEntryID || 0),
                    PrizeUSD: Number(p.prizeUSD || p.PrizeUSD || 0),
                    IsBot: Number(w.isBot || 0),
                    InviteRoom: w.invite_room || '',
                }, w.invite_room || '').catch(function(err) { console.error('GroupGame error:', err); });
                return;
            }

            if (event === 'saveState') {
                var a = args;
                if (a.length === 1 && typeof a[0] === 'object') {
                    var d = a[0];
                    connection.invoke('SaveState',
                        String(d.roomName || ''), String(d.boardState || ''),
                        Number(d.currentPlayer || 0), Number(d.p1Score || 0), Number(d.p2Score || 0)
                    ).catch(function(err) { console.error('SaveState error:', err); });
                } else {
                    connection.invoke('SaveState',
                        String(a[0] || ''), String(a[1] || ''),
                        Number(a[2] || 0), Number(a[3] || 0), Number(a[4] || 0)
                    ).catch(function(err) { console.error('SaveState error:', err); });
                }
                return;
            }

            var methodMap = {
                'move': 'Move', 'move_click': 'MoveClick',
                'sendEmoji': 'SendEmoji', 'updatetimer': 'Updatetimer',
                'active_status': 'ActiveStatus', 'giveup': 'Giveup',
                'toggleuser': 'Toggleuser', 'disconnect_game': 'DisconnectGame',
            };
            var method = methodMap[event] || event;
            connection.invoke(method, ...args).catch(function(err) {
                console.error('SignalR [' + method + ']:', err);
            });
        }

        return {
            on: on,
            emit: function(event) {
                var args = Array.prototype.slice.call(arguments, 1);
                if (!connection || !connected) {
                    if (event === 'joinGame' || event === 'groupGame') {
                        queue.push({ event: event, args: args });
                    }
                    return;
                }
                invokeMethod(event, args);
            },
            get id() { return connection && connection.connectionId ? connection.connectionId : ''; },
            get isConnected() { return connected; },
            disconnect: function() { stopRetry(); if (connection) connection.stop(); }
        };
    };
})();