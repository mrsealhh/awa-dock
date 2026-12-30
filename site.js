// AwaDock promo site — tiny dependency-free enhancements. Everything is usable without JS.
(function () {
  'use strict';

  var doc = document;
  var nav = doc.getElementById('site-nav');
  var toggle = nav ? nav.querySelector('.nav-toggle') : null;
  var links = doc.getElementById('site-nav-links');
  var reduceMotion = window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;

  // Sticky nav: stronger backdrop after scrolling.
  function updateScrolled() {
    if (!nav) return;
    nav.classList.toggle('scrolled', window.scrollY > 12);
  }
  updateScrolled();
  window.addEventListener('scroll', updateScrolled, { passive: true });

  // Mobile navigation menu (hidden links, primary CTAs stay visible).
  function setMenu(open) {
    if (!nav || !toggle) return;
    nav.classList.toggle('nav-open', open);
    toggle.setAttribute('aria-expanded', open ? 'true' : 'false');
    toggle.setAttribute('aria-label', open ? '关闭导航菜单' : '打开导航菜单');
  }
  if (toggle && nav) {
    toggle.addEventListener('click', function () {
      setMenu(!nav.classList.contains('nav-open'));
    });
    if (links) {
      links.addEventListener('click', function (event) {
        if (event.target && event.target.closest && event.target.closest('a')) setMenu(false);
      });
    }
    doc.addEventListener('keydown', function (event) {
      if (event.key === 'Escape' && nav.classList.contains('nav-open')) {
        setMenu(false);
        toggle.focus();
      }
    });
    doc.addEventListener('pointerdown', function (event) {
      if (!nav.classList.contains('nav-open')) return;
      if (nav.contains(event.target)) return;
      setMenu(false);
    });
    window.addEventListener('resize', function () {
      if (window.innerWidth > 1020) setMenu(false);
    });
  }

  // Scroll reveal (opt-in via JS; CSS only hides .reveal when .js is present).
  var revealItems = Array.prototype.slice.call(doc.querySelectorAll('.reveal'));
  if (revealItems.length) {
    if (reduceMotion || !('IntersectionObserver' in window)) {
      revealItems.forEach(function (el) { el.classList.add('in'); });
    } else {
      revealItems.forEach(function (el) {
        var siblings = el.parentElement ? Array.prototype.slice.call(el.parentElement.children).filter(function (c) {
          return c.classList && c.classList.contains('reveal');
        }) : [];
        var idx = Math.max(0, siblings.indexOf(el));
        el.style.setProperty('--d', String(Math.min(idx, 5)));
      });
      var revealObserver = new IntersectionObserver(function (entries, observer) {
        entries.forEach(function (entry) {
          if (!entry.isIntersecting) return;
          entry.target.classList.add('in');
          observer.unobserve(entry.target);
        });
      }, { rootMargin: '0px 0px -8% 0px', threshold: 0.08 });
      revealItems.forEach(function (el) { revealObserver.observe(el); });
    }
  }

  // Scrollspy: highlight the nav anchor for the section currently being read.
  var navAnchors = links ? Array.prototype.slice.call(links.querySelectorAll('a[href^="#"]')) : [];
  var sectionIds = navAnchors.map(function (a) { return a.getAttribute('href').slice(1); });
  var sections = sectionIds.map(function (id) { return doc.getElementById(id); }).filter(Boolean);
  if (sections.length && 'IntersectionObserver' in window) {
    var setActive = function (id) {
      navAnchors.forEach(function (a) {
        if (a.getAttribute('href') === '#' + id) a.setAttribute('aria-current', 'true');
        else a.removeAttribute('aria-current');
      });
    };
    var visible = {};
    var spy = new IntersectionObserver(function (entries) {
      entries.forEach(function (entry) {
        if (entry.isIntersecting) visible[entry.target.id] = true;
        else delete visible[entry.target.id];
      });
      var current = null;
      for (var i = 0; i < sectionIds.length; i++) {
        if (visible[sectionIds[i]]) { current = sectionIds[i]; break; }
      }
      if (current) setActive(current);
      else setActive('');
    }, { rootMargin: '-40% 0px -52% 0px', threshold: 0 });
    sections.forEach(function (section) { spy.observe(section); });
  }
})();
