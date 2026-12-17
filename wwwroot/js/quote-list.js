document.querySelectorAll('.quote-thumbnail').forEach(image => {
    const showFilename = () => { image.hidden = true; };
    image.addEventListener('error', showFilename, { once: true });
    if (image.complete && image.naturalWidth === 0) showFilename();
});
