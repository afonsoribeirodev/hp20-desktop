PREFIX ?= /usr/local

ifeq ($(OS),Windows_NT)
RID ?= win-x64
else
RID ?= linux-x64
endif

ifeq ($(RID),win-x64)
FRAMEWORK = net10.0-windows10.0.19041.0
else
FRAMEWORK = net10.0
endif

OUT = build/$(RID)/hp20-desktop
APPDIR = $(DESTDIR)$(PREFIX)/lib/hp20-desktop
BINDIR = $(DESTDIR)$(PREFIX)/bin
MENUDIR = $(DESTDIR)$(PREFIX)/share/applications

all:
	dotnet publish src/Hp20.App -c Release -f $(FRAMEWORK) -r $(RID) --self-contained -o $(OUT)

run: all
	./$(OUT)/hp20-desktop $(ARGS)

check:
	dotnet test tests/Hp20.Tests

# run make first
install:
	install -d $(APPDIR) $(BINDIR) $(MENUDIR)
	install -m 644 $(OUT)/* $(APPDIR)
	chmod 755 $(APPDIR)/hp20-desktop
	ln -sf $(PREFIX)/lib/hp20-desktop/hp20-desktop $(BINDIR)/hp20-desktop
	install -m 644 packaging/hp20-desktop.desktop $(MENUDIR)

uninstall:
	rm -rf $(APPDIR)
	rm -f $(BINDIR)/hp20-desktop $(MENUDIR)/hp20-desktop.desktop

dist: all
	tar czf build/hp20-desktop-$(RID).tar.gz -C build/$(RID) hp20-desktop

clean:
	rm -rf build src/*/bin src/*/obj tests/*/bin tests/*/obj

.PHONY: all run check install uninstall dist clean
