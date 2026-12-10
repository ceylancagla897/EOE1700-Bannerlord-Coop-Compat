<?xml version="1.0" encoding="utf-8"?>
<!-- EOE1700 Co-op: atolye duzeltmesi.
     Oyunun kendi atolyeleri (artisans, wood_WorkshopType) kalkan (shield, shield_2..4) uretir; Europe1700'de bu
     gruplardaki tum kalkanlar satilik degil (NotMerchandise), bu yuzden bu uretimler hammaddeyi (hardwood, iron)
     harcayip HICBIR SEY uretmiyor ("Workshop produces empty items"). Bu dosya sadece bu uretim satirlarini kaldirir. -->
<xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
  <xsl:output method="xml" indent="yes"/>
  <xsl:template match="@*|node()">
    <xsl:copy>
      <xsl:apply-templates select="@*|node()"/>
    </xsl:copy>
  </xsl:template>
  <xsl:template match="Production[Outputs/Output and not(Outputs/Output[not(@output='ItemCategory.shield' or @output='ItemCategory.shield_2' or @output='ItemCategory.shield_3' or @output='ItemCategory.shield_4')])]"/>
</xsl:stylesheet>
