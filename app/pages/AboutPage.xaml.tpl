<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <ScrollViewer VerticalScrollBarVisibility="Auto"><StackPanel Margin="36,12,36,28">
    <PageHeader Title="О проекте" Sub="Открытое приложение для обхода блокировок"/>
    <Border Style="{StaticResource Card}" Padding="26">
      <StackPanel Orientation="Horizontal"><Border Width="84" Height="84" CornerRadius="20" Margin="0,0,24,0"><Border.Background><LinearGradientBrush StartPoint="0,0" EndPoint="1,1"><GradientStop Color="#4CA0FF" Offset="0"/><GradientStop Color="#7B61FF" Offset="1"/></LinearGradientBrush></Border.Background><Icon Glyph="E72E" Size="38" Foreground="White" HorizontalAlignment="Center" VerticalAlignment="Center"/></Border>
        <StackPanel VerticalAlignment="Center"><TextBlock Text="Zapret KVN" FontSize="28" FontWeight="SemiBold"/><TextBlock Text="{Binding VersionLine}" Style="{StaticResource Muted}" FontSize="13"/><TextBlock Text="Каждый протокол работает на своём родном ядре, sing-box соединяет их с системой." Style="{StaticResource Muted}" FontSize="13" Margin="0,8,0,0" TextWrapping="Wrap" MaxWidth="560"/></StackPanel></StackPanel>
    </Border>
    <TextBlock Text="Ядра" Style="{StaticResource Section}"/>
    <Border Style="{StaticResource Card}" Padding="8"><ItemsControl ItemsSource="{Binding Cores}"><ItemsControl.ItemTemplate><DataTemplate>
      <Grid Height="52" Margin="8,0"><Grid.ColumnDefinitions><ColumnDefinition Width="170"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><TextBlock Text="{Binding Name}" FontWeight="SemiBold" VerticalAlignment="Center"/><TextBlock Grid.Column="1" Text="{Binding Role}" Style="{StaticResource Muted}" VerticalAlignment="Center"/><TextBlock Grid.Column="2" Text="{Binding Version}" Style="{StaticResource Mono}" VerticalAlignment="Center"/></Grid>
    </DataTemplate></ItemsControl.ItemTemplate></ItemsControl></Border>
    <Row Icon="E897" Title="Экскурсия по приложению" Desc="Короткий показ: где что находится и с чего начать"><Button Content="Показать экскурсию" Command="{Binding StartTourCmd}" Padding="14,6"/></Row>
    <Row Icon="E946" Title="Dev-сборка" Desc="Первая сборка нового приложения: без автообновления, несколько протоколов и страниц ещё впереди"/>
  </StackPanel></ScrollViewer>
</UserControl>
