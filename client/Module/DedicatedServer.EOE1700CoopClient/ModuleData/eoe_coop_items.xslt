<?xml version="1.0" encoding="utf-8"?>
<!-- EOE1700 Co-op Client Fix: el bombasi (bs_throwing_bomb) istif miktari 2 -> 8.
     Bannerlord bu dosyayi, bu modulden ONCE yuklenen modullerin birlestirilmis Items XML'ine uygular
     (MBObjectManager.CreateMergedXmlFile). Bu yuzden bu modul Europe1700'den SONRA yuklenmeli. -->
<xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
  <xsl:output method="xml" indent="yes"/>
  <xsl:template match="@*|node()">
    <xsl:copy>
      <xsl:apply-templates select="@*|node()"/>
    </xsl:copy>
  </xsl:template>
  <xsl:template match="Item[@id='bs_throwing_bomb']/ItemComponent/Weapon/@stack_amount">
    <xsl:attribute name="stack_amount">8</xsl:attribute>
  </xsl:template>
</xsl:stylesheet>
