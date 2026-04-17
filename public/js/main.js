////////////////////////////////////////////////////////////
// MAIN
////////////////////////////////////////////////////////////
var stageW = 1280;
var stageH = 768;
var contentW = 1024;
var contentH = 576;

var viewport = { isLandscape: true };
var landscapeSize = { w: stageW, h: stageH, cW: contentW, cH: contentH };
var portraitSize = { w: 768, h: 1024, cW: 576, cH: 900 };

function initMain() {
    if (!$.browser.mobile || !isTablet) {
        $('#canvasHolder').show();
    }

    initGameCanvas(stageW, stageH);
    const urlParams = new URLSearchParams(window.location.search);
    const errMessage = urlParams.get('e');
    const tokenkey = urlParams.get('t');

    if (errMessage !== null && errMessage !== undefined && errMessage !== '') {
        var errorHtml = `<!DOCTYPE html><html lang="en"><head><meta charset="UTF-8">
        <meta name="viewport" content="width=device-width, initial-scale=1.0">
        <title>${errMessage}</title>
        <link href="https://stackpath.bootstrapcdn.com/bootstrap/4.5.2/css/bootstrap.min.css" rel="stylesheet">
        </head><body style="background-color: none !important;">
        <div class="container"><div class="row mt-5"><div class="col-md-6 offset-md-3">
        <div class="alert alert-danger">${errMessage}</div>
        </div></div></div></body></html>`;
        $('body').css('background', 'none');
        $('body').html(errorHtml);

    } else if (tokenkey !== null && tokenkey !== undefined && tokenkey !== '' && tokenkey !== 'null') {
        localStorage.setItem('t', tokenkey);

        $.ajax({
            url: '/user/info?t=' + encodeURIComponent(tokenkey),
            type: 'GET',
            success: function (response) {
                if (response && response.error && response.username) delete response.error;
                if (!response || !response.username) {
                    window.location.replace('/login?t=' + tokenkey);
                    return;
                }
                buildGameCanvas(response);
                buildGameButton();
                // goPage('players') → createSocket() → joinGame →
                // server reconnects to existing room (resumeGame) or enters matchmaking
                goPage('players');
                checkMobileOrientation();
                resizeCanvas();
            },
            error: function () {
                window.location.replace('/login?t=' + tokenkey);
            }
        });
    }
}

var windowW = windowH = 0;
var scalePercent = 0;
var offset = { x: 0, y: 0, left: 0, top: 0 };

function resizeGameFunc() {
    setTimeout(function () {
        $('.mobileRotate').css('left', checkContentWidth($('.mobileRotate')));
        $('.mobileRotate').css('top', checkContentHeight($('.mobileRotate')));
        windowW = window.innerWidth;
        windowH = window.innerHeight;
        scalePercent = windowW / contentW;
        if ((contentH * scalePercent) > windowH) scalePercent = windowH / contentH;
        scalePercent = scalePercent > 1 ? 1 : scalePercent;
        if (windowW > stageW && windowH > stageH && windowW > stageW) {
            scalePercent = windowW / stageW;
            if ((stageH * scalePercent) > windowH) scalePercent = windowH / stageH;
        }
        var newCanvasW = stageW * scalePercent;
        var newCanvasH = stageH * scalePercent;
        offset.left = newCanvasW > windowW ? -((newCanvasW) - windowW) : windowW - newCanvasW;
        offset.top  = newCanvasH > windowH ? -((newCanvasH) - windowH) : windowH - newCanvasH;
        offset.x = offset.left < 0 ? Math.abs((offset.left / scalePercent) / 2) : 0;
        offset.y = offset.top  < 0 ? Math.abs((offset.top  / scalePercent) / 2) : 0;
        $('canvas').css({ width: newCanvasW, height: newCanvasH, left: offset.left / 2, top: offset.top / 2 });
        if (typeof initSocket == 'function' && multiplayerSettings.enable) {
            $('.resizeFont').each(function () {
                $(this).css('font-size', Math.round(Number($(this).attr('data-fontsize')) * scalePercent));
            });
            $('#roomWrapper, #notificationHolder').css({ width: newCanvasW, height: newCanvasH, left: offset.left / 2, top: offset.top / 2 });
        }
        $(window).scrollTop(0);
        resizeCanvas();
        if (typeof resizeScore == 'function') resizeScore();
    }, 100);
}

